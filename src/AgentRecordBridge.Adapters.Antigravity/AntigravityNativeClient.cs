using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentRecordBridge.AdapterSupport;

namespace AgentRecordBridge.Adapters.Antigravity;

public sealed record AntigravityNativeHistory(string NativeId, string Status, string Version,
    JsonElement Metadata, IReadOnlyList<JsonElement> Steps, byte[] Summary, bool HasParentReferences = false);

/// <summary>The native reader always runs against a disposable, isolated copy. Tests inject synthetic readers.</summary>
public interface IAntigravityNativeReader
{
    Task<AntigravityNativeHistory> ReadAsync(string snapshot, string nativeId, string? title, CancellationToken cancellationToken);
}

public sealed class AntigravityNativeClient : IAntigravityNativeReader
{
    private const int MaximumResponse = 64 * 1024 * 1024;
    private static readonly Regex HttpPort = new(@"listening on \w+ port at (\d+) for HTTP\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex Version = new(@"Language server version:\s*([^\s]+)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public async Task<AntigravityNativeHistory> ReadAsync(string snapshot, string nativeId, string? title, CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(nativeId, "D", out _)) throw new ArgumentException("无效的 Antigravity 会话 ID。");
        cancellationToken.ThrowIfCancellationRequested();
        using var scratch = new AntigravityScratch();
        var root = Path.Combine(scratch.Path, "gemini", "antigravity");
        Directory.CreateDirectory(Path.Combine(root, "conversations"));
        SnapshotFiles.Copy(snapshot, Path.Combine(root, "conversations", nativeId + Path.GetExtension(snapshot)), cancellationToken);
        var binary = FindBinary();
        var installedVersion = AntigravityInstallation.Version(binary);
        var help = await HelpAsync(binary, scratch.Path, cancellationToken).ConfigureAwait(false);
        foreach (var flag in new[] { "gemini_dir", "app_data_dir", "standalone", "disable_telemetry", "api_server_url", "cloud_code_endpoint" })
            if (!help.Contains("-" + flag + "=", StringComparison.Ordinal))
                throw new IOException("Antigravity 原生服务缺少隔离读取所需的参数：" + flag + "。当前版本的数据接口尚不兼容。");

        var secret = Guid.NewGuid().ToString("N");
        var info = StartInfo(binary, scratch.Path);
        foreach (var argument in new[] { "--standalone", "--disable_telemetry", "--gemini_dir=" + Path.Combine(scratch.Path, "gemini"),
                     "--app_data_dir=antigravity", "--api_server_url=http://127.0.0.1:1", "--cloud_code_endpoint=http://127.0.0.1:1" })
            info.ArgumentList.Add(argument);
        if (help.Contains("-subclient_type=", StringComparison.Ordinal)) info.ArgumentList.Add("--subclient_type=hub");
        if (help.Contains("-override_ide_name=", StringComparison.Ordinal)) info.ArgumentList.Add("--override_ide_name=antigravity");
        if (installedVersion is not null && help.Contains("-override_ide_version=", StringComparison.Ordinal)) info.ArgumentList.Add("--override_ide_version=" + installedVersion);
        if (help.Contains("-csrf_token=", StringComparison.Ordinal)) info.ArgumentList.Add("--csrf_token=" + secret);
        info.Environment["ANTIGRAVITY_SERVER_CSRF_TOKEN"] = secret;
        using var process = new Process { StartInfo = info };
        if (!process.Start()) throw new IOException("无法启动 Antigravity 原生读取服务。");
        process.StandardInput.Close();
        var portReady = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var isolatedStorage = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nativeVersion = "未知版本";
        long responseBytes = 0;
        var operation = "启动";
        var stderr = Pump(process.StandardError);
        var stdout = Pump(process.StandardOutput);
        try
        {
            using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            startup.CancelAfter(TimeSpan.FromSeconds(20));
            var exit = process.WaitForExitAsync(startup.Token);
            await Task.WhenAny(portReady.Task, exit).WaitAsync(startup.Token).ConfigureAwait(false);
            if (!portReady.Task.IsCompletedSuccessfully) throw new IOException("Antigravity 原生读取服务提前退出，尚未写入目标记录。");
            var port = await portReady.Task.ConfigureAwait(false);
            await isolatedStorage.Task.WaitAsync(startup.Token).ConfigureAwait(false);
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
            { BaseAddress = new Uri($"http://127.0.0.1:{port}/exa.language_server_pb.LanguageServerService/"), Timeout = TimeSpan.FromSeconds(25) };
            client.DefaultRequestHeaders.Add("X-Codeium-Csrf-Token", secret);
            client.DefaultRequestHeaders.Add("Connect-Protocol-Version", "1");
            // These are the only allowed native operations: read local history and annotate its disposable copy.
            await Rpc("LoadTrajectory", new { cascadeId = nativeId }).ConfigureAwait(false);
            var response = await Rpc("GetCascadeTrajectory", new { cascadeId = nativeId, trajectoryVerbosity = 3, disableRehydration = true }).ConfigureAwait(false);
            if (!response.TryGetProperty("trajectory", out var trajectory) || trajectory.Text("cascadeId") != nativeId)
                throw new InvalidDataException("Antigravity 原生读取返回的会话身份不匹配。");
            var steps = trajectory.Array("steps").Select(e => e.Clone()).ToList();
            var total = response.Int("numTotalSteps", steps.Count);
            if (total is < 0 or > 100000 || total < steps.Count) throw new InvalidDataException("Antigravity 历史条数超出读取上限或协议不一致。");
            while (steps.Count < total)
            {
                var page = await Rpc("GetCascadeTrajectorySteps", new { cascadeId = nativeId, stepOffset = steps.Count,
                    trajectoryVerbosity = 3, disableRehydration = true }).ConfigureAwait(false);
                var entries = page.Array("steps").ToArray();
                if (entries.Length == 0 || steps.Count + entries.Length > total) throw new InvalidDataException("Antigravity 历史分页不完整，请刷新后重试。");
                steps.AddRange(entries.Select(e => e.Clone()));
            }
            if (title is not null)
                await Rpc("UpdateConversationAnnotations", new { cascadeId = nativeId, annotations = new { title }, mergeAnnotations = true }).ConfigureAwait(false);
            byte[] summary = [];
            if (title is not null)
            {
                // Native summary publication is asynchronous after LoadTrajectory / annotations.
                // A bounded read-only retry confirms visibility instead of treating the first empty list as corruption.
                for (var attempt = 0; attempt < 50; attempt++)
                {
                    var summaries = ProtoMessage.Read(await Request("GetAllCascadeTrajectories", new { }, binaryResponse: true).ConfigureAwait(false));
                    summary = summaries.Messages(1).FirstOrDefault(e => e.Text(1) == nativeId)?.Data(2).ToArray() ?? [];
                    if (summary.Length > 0 && AntigravityStore.FromSummary(summary).Title == title) break;
                    await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                }
                if (summary.Length == 0) throw new InvalidDataException("Antigravity 原生服务未注册读取的会话。");
            }
            return new(nativeId, response.Text("status"), installedVersion ?? "应用版本未知（服务报告 " + nativeVersion + "）", trajectory.Object("metadata").Clone(), steps, summary,
                trajectory.Array("parentReferences").Any());

            async Task<JsonElement> Rpc(string method, object body)
            {
                using var doc = JsonDocument.Parse(await Request(method, body, false).ConfigureAwait(false));
                return doc.RootElement.Clone();
            }
            async Task<byte[]> Request(string method, object body, bool binaryResponse)
            {
                operation = method;
                cancellationToken.ThrowIfCancellationRequested();
                // ResponseHeadersRead ends HttpClient's timeout at the headers; bound body reads too.
                using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                requestTimeout.CancelAfter(TimeSpan.FromSeconds(25));
                var requestToken = requestTimeout.Token;
                using var request = new HttpRequestMessage(HttpMethod.Post, method);
                // Connect unary protobuf responses require a protobuf request too. The only binary RPC has an empty request.
                request.Content = binaryResponse ? new ByteArrayContent([]) : new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                if (binaryResponse) request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/proto");
                using var reply = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestToken).ConfigureAwait(false);
                if (!reply.IsSuccessStatusCode) throw new IOException($"Antigravity 原生读取失败：{method}（HTTP {(int)reply.StatusCode}）。未将其视为兼容成功。");
                if (reply.Content.Headers.ContentLength > MaximumResponse) throw new InvalidDataException("Antigravity 原生响应超过 64 MiB。");
                await using var input = await reply.Content.ReadAsStreamAsync(requestToken).ConfigureAwait(false);
                using var output = new MemoryStream();
                var buffer = new byte[81920];
                int count;
                while ((count = await input.ReadAsync(buffer, requestToken).ConfigureAwait(false)) > 0)
                {
                    if (output.Length + count > MaximumResponse) throw new InvalidDataException("Antigravity 原生响应超过 64 MiB。");
                    responseBytes += count;
                    if (responseBytes > SnapshotFiles.MaximumBytes) throw new InvalidDataException("Antigravity 完整响应超过 256 MiB。");
                    output.Write(buffer, 0, count);
                }
                return output.ToArray();
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new IOException("Antigravity 原生读取超时（" + operation + "），尚未确认兼容性。"); }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
        }

        async Task Pump(StreamReader reader)
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                var match = HttpPort.Match(line);
                if (match.Success && int.TryParse(match.Groups[1].Value, out var port) && port is > 0 and < 65536) portReady.TrySetResult(port);
                var version = Version.Match(line);
                if (version.Success) nativeVersion = version.Groups[1].Value;
                if (line.Contains("Using file-based token storage", StringComparison.Ordinal)) isolatedStorage.TrySetResult();
                // Never retain native logs, OAuth URLs, tokens or conversation contents.
            }
        }
    }

    private static ProcessStartInfo StartInfo(string binary, string home)
    {
        var info = new ProcessStartInfo(binary) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, WorkingDirectory = home };
        info.Environment.Clear();
        foreach (var name in new[] { "PATH", "SystemRoot", "WINDIR", "TEMP", "TMP", "TMPDIR" })
            if (Environment.GetEnvironmentVariable(name) is { } value) info.Environment[name] = value;
        foreach (var name in new[] { "HOME", "USERPROFILE", "XDG_CONFIG_HOME", "XDG_CACHE_HOME" }) info.Environment[name] = home;
        info.Environment["APPDATA"] = Path.Combine(home, "roaming");
        info.Environment["LOCALAPPDATA"] = Path.Combine(home, "local");
        // The first-party service selects file token storage for SSH sessions. Directory isolation
        // alone is insufficient: otherwise it can consult the user's OS keyring. Require its
        // file-storage acknowledgement before sending any history request. No SSH is started.
        info.Environment["SSH_CLIENT"] = "127.0.0.1 1 1";
        info.Environment["SSH_CONNECTION"] = "127.0.0.1 1 127.0.0.1 1";
        return info;
    }

    private static async Task<string> HelpAsync(string binary, string home, CancellationToken token)
    {
        var info = StartInfo(binary, home);
        info.ArgumentList.Add("--help");
        using var process = new Process { StartInfo = info };
        if (!process.Start()) throw new IOException("无法检查 Antigravity 原生接口。");
        process.StandardInput.Close();
        var stdout = ReadBounded(process.StandardOutput);
        var stderr = ReadBounded(process.StandardError);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return await stdout.ConfigureAwait(false) + await stderr.ConfigureAwait(false);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
        }
        static async Task<string> ReadBounded(StreamReader reader)
        {
            var result = new StringBuilder(); var buffer = new char[4096]; int count;
            while ((count = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                if (result.Length < 128 * 1024) result.Append(buffer, 0, Math.Min(count, 128 * 1024 - result.Length));
            return result.ToString();
        }
    }

    private static string FindBinary()
    {
        if (Environment.GetEnvironmentVariable("ANTIGRAVITY_LANGUAGE_SERVER") is { Length: > 0 } configured)
            return File.Exists(configured) ? Path.GetFullPath(configured) : throw new IOException("指定的 Antigravity 原生服务不存在。");
        var roots = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            foreach (var parent in new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
                foreach (var name in new[] { "Antigravity", "Antigravity IDE" }) roots.Add(Path.Combine(parent, name, "resources"));
        }
        else if (OperatingSystem.IsMacOS())
            foreach (var parent in new[] { "/Applications", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications") })
                foreach (var name in new[] { "Antigravity", "Antigravity IDE" }) roots.Add(Path.Combine(parent, name + ".app", "Contents", "Resources"));
        else roots.AddRange(["/usr/share/antigravity/resources", "/usr/share/antigravity-ide/resources", "/opt/Antigravity/resources", "/opt/antigravity/resources"]);
        foreach (var root in roots)
            foreach (var relative in new[] { "bin/language_server.exe", "bin/language_server", "app/extensions/antigravity/bin/language_server_windows_x64.exe",
                         "app/extensions/antigravity/bin/language_server_macos_arm", "app/extensions/antigravity/bin/language_server_macos",
                         "app/extensions/antigravity/bin/language_server_linux_x64", "app/extensions/antigravity/bin/language_server_linux_arm" })
                if (File.Exists(Path.Combine(root, relative))) return Path.Combine(root, relative);
        throw new IOException("未找到 Antigravity 原生读取服务。请安装 Antigravity；自定义安装可设置 ANTIGRAVITY_LANGUAGE_SERVER。");
    }
}

internal static class AntigravityJson
{
    private static readonly JsonElement Empty = JsonSerializer.SerializeToElement(new { });
    public static string Text(this JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var child)
        && child.ValueKind == JsonValueKind.String ? child.GetString() ?? "" : "";
    public static int Int(this JsonElement value, string name, int fallback = 0) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var child)
        && child.ValueKind == JsonValueKind.Number && child.TryGetInt32(out var number) ? number : fallback;
    public static JsonElement Object(this JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var child)
        && child.ValueKind == JsonValueKind.Object ? child : Empty;
    public static IEnumerable<JsonElement> Array(this JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var child)
        && child.ValueKind == JsonValueKind.Array ? child.EnumerateArray() : [];
}
