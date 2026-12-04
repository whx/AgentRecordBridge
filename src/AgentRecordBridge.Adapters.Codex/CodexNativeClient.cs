using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AgentRecordBridge.AdapterSupport;
using AgentRecordBridge.Domain.Records;

namespace AgentRecordBridge.Adapters.Codex;

public interface ICodexNativeClient
{
    string? FindExecutable();
    Task<string> GetVersionAsync(CancellationToken token);
    Task CheckCompatibilityAsync(CancellationToken token);
    Task RegisterAsync(string root, string path, string id, string workspace, string title, IReadOnlyList<RecordEntry> entries, CancellationToken token);
}

/// <summary>Registers through the installed first-party app-server; never sends turn/start.</summary>
public sealed class CodexNativeClient : ICodexNativeClient
{
    public async Task<string> GetVersionAsync(CancellationToken token)
    {
        var exe = FindExecutable();
        if (exe is null) return "";
        SnapshotFiles.AssertLocalFile(exe);
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("--version");
        using var process = Process.Start(start) ?? throw new IOException("无法检测 Codex 版本。");
        var errors = DrainErrors(process);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var version = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0 ? version.Trim().Replace("codex-cli ", "", StringComparison.Ordinal) : "";
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            await errors;
        }
    }
    public string? FindExecutable()
    {
        var configured = Environment.GetEnvironmentVariable("AGENTRECORD_CODEX_EXE");
        if (!string.IsNullOrEmpty(configured) && File.Exists(configured)) return configured;
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var candidate = Path.Combine(directory, OperatingSystem.IsWindows() ? "codex.exe" : "codex");
            if (File.Exists(candidate)) return candidate;
        }
        var bin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenAI", "Codex", "bin");
        if (Directory.Exists(bin))
            return Directory.EnumerateDirectories(bin).OrderByDescending(Directory.GetLastWriteTimeUtc)
                .Select(p => Path.Combine(p, "codex.exe")).FirstOrDefault(File.Exists);
        return null;
    }

    public async Task CheckCompatibilityAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Probe in an empty owned home, never a developer's real history/config directory.
        var parent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "AgentRecordBridge"));
        var root = Path.Combine(parent, "codex-probe-" + Guid.NewGuid().ToString("N"));
        SnapshotFiles.AssertLocalFile(root);
        Directory.CreateDirectory(root);
        try
        {
            await WithServerAsync(root, root, async call =>
            {
                var list = await call("thread/list", new { limit = 1 });
                if (list.Field("data").ValueKind != JsonValueKind.Array)
                    throw new IOException("Codex app-server 返回了无法识别的会话列表格式。");
            }, token, TimeSpan.FromSeconds(15));
        }
        finally
        {
            try
            {
                if (Path.GetDirectoryName(Path.GetFullPath(root)) != parent || !Path.GetFileName(root).StartsWith("codex-probe-", StringComparison.Ordinal))
                    throw new InvalidOperationException("探测目录不属于本次检查。");
                SnapshotFiles.AssertLocalFile(root);
                Directory.Delete(root, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public Task RegisterAsync(string root, string path, string id, string workspace, string title, IReadOnlyList<RecordEntry> entries, CancellationToken token) =>
        WithServerAsync(root, workspace, async call =>
        {
            await call("thread/resume", new { threadId = id, path, cwd = workspace, approvalPolicy = "on-request", sandbox = "read-only" });
            await call("thread/name/set", new { threadId = id, name = title });
            var read = await call("thread/read", new { threadId = id, includeTurns = true });
            var thread = read.Field("thread");
            if (thread.String("id") != id || thread.Field("turns").ValueKind != JsonValueKind.Array || thread.Field("turns").GetArrayLength() == 0)
                throw new IOException("Codex 未能读取导入的历史消息；已保留恢复目录及待检查回执。");
            VerifyNativeHistory(thread, entries);
        }, token, TimeSpan.FromSeconds(60));

    private async Task WithServerAsync(string root, string workspace,
        Func<Func<string, object, Task<JsonElement>>, Task> action, CancellationToken token, TimeSpan deadline)
    {
        token.ThrowIfCancellationRequested();
        var exe = FindExecutable() ?? throw new IOException("未找到 Codex 程序，请安装或设置 AGENTRECORD_CODEX_EXE。");
        SnapshotFiles.AssertLocalFile(exe);
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false), WorkingDirectory = workspace,
        };
        start.ArgumentList.Add("app-server");
        start.Environment["CODEX_HOME"] = root;
        start.Environment["CODEX_SQLITE_HOME"] = root;
        using var process = Process.Start(start) ?? throw new IOException("无法启动 Codex app-server。");
        // Drain stderr without retaining potential profile diagnostics.
        var drain = DrainErrors(process);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(deadline);
        var next = 0;
        try
        {
            await Call("initialize", new { clientInfo = new { name = "agentrecordbridge", version = "0.1" }, capabilities = new { experimentalApi = true } });
            await process.StandardInput.WriteLineAsync("{\"method\":\"initialized\",\"params\":{}}");
            await process.StandardInput.FlushAsync(timeout.Token);
            await action(Call);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new IOException("Codex app-server 响应超时，请检查本机程序后重试。"); }
        finally
        {
            process.StandardInput.Close();
            using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await process.WaitForExitAsync(shutdown.Token); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
            await drain;
        }

        async Task<JsonElement> Call(string method, object parameters)
        {
            var requestId = ++next;
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { id = requestId, method, @params = parameters }).AsMemory(), timeout.Token);
            await process.StandardInput.FlushAsync(timeout.Token);
            while (true)
            {
                var line = await process.StandardOutput.ReadLineAsync(timeout.Token) ?? throw new IOException("Codex app-server 提前退出。");
                if (line.Length > 128_000_000) throw new IOException("Codex 响应超过上限。");
                using var json = JsonDocument.Parse(line);
                var response = json.RootElement;
                if (!response.TryGetProperty("id", out var responseId) || !responseId.TryGetInt32(out var value) || value != requestId) continue;
                if (response.TryGetProperty("error", out var error)) throw new IOException($"Codex app-server 的 {method} 调用失败：" + error.String("message"));
                if (!response.TryGetProperty("result", out var result)) throw new IOException("Codex app-server 返回了无法识别的响应。");
                return result.Clone();
            }
        }
    }

    private static async Task DrainErrors(Process process)
    {
        var buffer = new char[4096];
        while (await process.StandardError.ReadAsync(buffer) > 0) { }
    }

    private static void VerifyNativeHistory(JsonElement thread, IReadOnlyList<RecordEntry> entries)
    {
        var turns = thread.Field("turns").Items().ToArray();
        var items = turns.SelectMany(t => t.Field("items").Items()).ToArray();
        if (turns.Any(t => t.String("status") != "completed") || items.Length != entries.Count)
            throw new IOException("Codex 原生历史数量或回合状态不匹配；已保留待检查回执。");
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var item = items[i];
            var matches = entry.Kind switch
            {
                RecordEntryKind.Reasoning => item.String("type") == "reasoning" &&
                    item.Field("summary").Items().Select(p => p.GetString()).SequenceEqual(new[] { entry.Text }),
                RecordEntryKind.Tool => item.String("type") == "dynamicToolCall" && item.String("status") == "completed" &&
                    item.Field("success").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined &&
                    item.Field("contentItems").Items().Select(p => p.String("text")).SequenceEqual(new[] { entry.Text }),
                RecordEntryKind.User => item.String("type") == "userMessage" &&
                    item.Field("content").Items().Select(p => p.String("text")).SequenceEqual(new[] { entry.Text }),
                _ => item.String("type") == "agentMessage" && item.String("text") == HistoryText.ForMessage(entry),
            };
            if (!matches) throw new IOException($"Codex 未能保留第 {i + 1} 条历史的原生类型或正文；已保留待检查回执。");
        }
    }
}
