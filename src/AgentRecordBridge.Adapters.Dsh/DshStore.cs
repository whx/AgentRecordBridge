using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentRecordBridge.AdapterSupport;
using AgentRecordBridge.Domain.Records;

namespace AgentRecordBridge.Adapters.Dsh;

internal static class DshStore
{
    private static readonly Regex Filename = new(@"^session(?:\.v([1-9][0-9]*))?\.jsonl(?:\.zstd)?$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    public static string Root(string path)
    {
        var root = StorePaths.NormalizeRoot(path);
        SnapshotFiles.AssertLocalFile(root);
        return root;
    }
    public static int Generation(string path)
    {
        var match = Filename.Match(Path.GetFileName(path));
        return match.Success ? (match.Groups[1].Success ? int.Parse(match.Groups[1].Value) : 0) : -1;
    }
    public static IEnumerable<string> Logs(string root, CancellationToken token)
    {
        var sessions = Path.Combine(root, "sessions");
        if (!Directory.Exists(sessions)) yield break;
        StorePaths.RejectLinks(root, sessions);
        var count = 0;
        foreach (var project in Directory.EnumerateDirectories(sessions))
        {
            token.ThrowIfCancellationRequested(); StorePaths.RejectLinks(root, project);
            foreach (var session in Directory.EnumerateDirectories(project))
            {
                token.ThrowIfCancellationRequested(); StorePaths.RejectLinks(root, session);
                if (++count > 10001) throw new IOException("dsh 会话目录超过 10000 条上限。");
                var files = Directory.EnumerateFiles(session).Where(p => Generation(p) >= 0).OrderByDescending(Generation).ToArray();
                if (files.Length == 0) continue;
                var candidates = files.Where(p => Generation(p) == Generation(files[0])).ToArray();
                if (candidates.Length != 1) throw new IOException("同一 dsh 会话同时有压缩和明文版本，不能确定有效内容。");
                StorePaths.RejectLinks(root, candidates[0]);
                yield return candidates[0];
            }
        }
    }
    public static bool Compression(string root, CancellationToken token)
    {
        var modes = Logs(root, token).Select(p => p.EndsWith(".zstd", StringComparison.Ordinal)).Distinct().ToArray();
        if (modes.Length > 1) throw new IOException("dsh 存储混用了不同压缩模式，请选择单一 JSONL 数据根目录。");
        return modes.Length == 0 || modes[0];
    }
    public static string RecordPath(RecordLocator locator)
    {
        if (locator.AgentId != "dsh") throw new ArgumentException("记录不属于 dsh。");
        var root = Root(locator.SourceRoot);
        if (Path.IsPathRooted(locator.RelativePath)) throw new IOException("无效的会话相对路径。");
        var path = Path.GetFullPath(Path.Combine(root, locator.RelativePath));
        if (!path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) throw new IOException("会话路径越界。");
        StorePaths.RejectLinks(root, path);
        if (Generation(path) < 0) throw new IOException("无效的 dsh 日志名称。");
        return path;
    }
    public static string ProjectKey(string path)
    {
        var text = new StringBuilder(); var separator = false;
        foreach (var ch in path)
        {
            if (ch is '/' or '\\' or ':') { if (!separator) text.Append('-'); separator = true; }
            else { text.Append(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-' ? ch.ToString() : "~" + ((int)ch).ToString("X4")); separator = false; }
        }
        var slug = text.ToString().TrimStart('-'); if (slug.Length == 0) slug = "root";
        return "--" + slug[..Math.Min(slug.Length, 251)] + "--";
    }
    public static bool IsReadError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException
        or InvalidOperationException or OverflowException or FormatException or ZstdSharp.ZstdException;
}
