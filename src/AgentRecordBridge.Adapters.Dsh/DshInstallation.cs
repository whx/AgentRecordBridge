using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentRecordBridge.AdapterSupport;

namespace AgentRecordBridge.Adapters.Dsh;

public sealed record DshInstallationInfo(string? Version, int? SessionFormat, bool IsRunning);
public interface IDshInstallation { DshInstallationInfo Inspect(); }

public sealed class DshInstallation : IDshInstallation
{
    public DshInstallationInfo Inspect()
    {
        var running = false; string? executable = Environment.GetEnvironmentVariable("AGENTRECORD_DSH_EXE");
        foreach (var process in Process.GetProcessesByName("DeepSeek Harness"))
        {
            using (process)
            {
                running = true;
                try { executable ??= process.MainModule?.FileName; }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            }
        }
        executable ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "DeepSeek Harness", "DeepSeek Harness.exe");
        try
        {
            var asar = Path.Combine(Path.GetDirectoryName(executable)!, "resources", "app.asar");
            var package = ReadAsar(asar, "package.json");
            var types = ReadAsar(asar, "dsh/node_modules/@deepseek-ai/dsh-session/lib/types/types.js");
            using var meta = JsonDocument.Parse(package);
            var match = Regex.Match(types, @"SESSION_FORMAT_VERSION\s*=\s*(\d+)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            return new(meta.RootElement.String("version"), match.Success ? int.Parse(match.Groups[1].Value) : null, running);
        }
        catch (Exception ex) when (DshStore.IsReadError(ex)) { return new(null, null, running); }
    }
    private static string ReadAsar(string path, string item)
    {
        SnapshotFiles.AssertLocalFile(path);
        using var input = File.OpenRead(path); using var reader = new BinaryReader(input);
        var header = reader.ReadBytes(16);
        if (header.Length != 16) throw new InvalidDataException("dsh 安装包元数据不完整。");
        var length = BitConverter.ToUInt32(header, 12); var start = 8L + BitConverter.ToUInt32(header, 4);
        if (length > 32 * 1024 * 1024 || start < 16 + length) throw new InvalidDataException("dsh 安装包目录过大。");
        using var json = JsonDocument.Parse(reader.ReadBytes((int)length));
        var node = json.RootElement;
        foreach (var part in item.Split('/')) node = node.Field("files").Field(part);
        var size = node.Field("size").GetInt32(); var offset = long.Parse(node.String("offset"));
        if (size is < 0 or > 1024 * 1024 || offset < 0 || start + offset > input.Length - size) throw new InvalidDataException("dsh 安装包元数据越界。");
        input.Position = start + offset;
        return Encoding.UTF8.GetString(reader.ReadBytes(size));
    }
}
