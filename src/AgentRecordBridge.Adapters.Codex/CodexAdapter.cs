using System.Text.Json;
using AgentRecordBridge.AdapterSupport;
using AgentRecordBridge.Abstractions.Records;
using AgentRecordBridge.Domain.Agents;
using AgentRecordBridge.Domain.Records;

namespace AgentRecordBridge.Adapters.Codex;

public sealed partial class CodexAdapter : IRecordTransferAdapter
{
    public AgentDescriptor Descriptor { get; } = new(
        "codex", "Codex", "自动读取本机 Codex 会话，预览消息与文件引用。",
        AgentCapabilities.ReadRecords | AgentCapabilities.ReadFileReferences | AgentCapabilities.ReadArchivedRecords |
        AgentCapabilities.ReadAssets | AgentCapabilities.ExportRecords | AgentCapabilities.ImportRecords, AdapterMaturity.Experimental);

    public string GetDefaultSourcePath()
    {
        var configured = Environment.GetEnvironmentVariable("CODEX_HOME");
        return string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex")
            : configured;
    }

    public Task<RecordScanResult> ScanAsync(string sourceRoot, bool includeArchived, CancellationToken cancellationToken) =>
        Task.Run(() => Scan(sourceRoot, includeArchived, cancellationToken), cancellationToken);

    public Task<RecordPreview> ReadAsync(RecordLocator locator, CancellationToken cancellationToken) => Task.Run(() =>
    {
        if (!string.Equals(locator.AgentId, Descriptor.Id, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("记录不属于 Codex。", nameof(locator));
        var root = NormalizeRoot(locator.SourceRoot);
        var path = ResolveRollout(root, locator.RelativePath);
        var header = ReadHeader(path, cancellationToken);
        if (header.Id != locator.NativeId) throw new IOException("记录文件已变化，请刷新会话列表。");
        return RolloutPreview.Read(path, header.Id, header.WorkingDirectory, cancellationToken);
    }, cancellationToken);

    private static RecordScanResult Scan(string sourceRoot, bool includeArchived, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var root = NormalizeRoot(sourceRoot);
        var records = new List<RecordSummary>();
        var notices = new List<ReadNotice>();
        if (!Directory.Exists(root))
        {
            notices.Add(new("source_missing", "没有找到 Codex 数据目录。可先在 Codex 中创建一次会话，或在高级选项中指定已有目录。", root));
            return new(records.AsReadOnly(), notices.AsReadOnly(), 0);
        }
        RejectLinks(root, root);
        var titles = ReadTitles(root, notices, token);
        var logicalPaths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var examined = 0;
        var foundStore = false;
        // Inspect both stores before filtering: an older segment may remain active
        // after the most recent segment has been archived.
        foreach (var name in new[] { "sessions", "archived_sessions" })
        {
            var directory = Path.Combine(root, name);
            if (!Directory.Exists(directory)) continue;
            foundStore = true;
            foreach (var discovered in EnumerateFiles(root, directory, notices, token))
            {
                token.ThrowIfCancellationRequested();
                // Prefer the live plain representation if both exist. The compressed copy may be stale.
                if (!logicalPaths.Add(PlainPath(discovered))) continue;
                if (examined >= 10_000)
                {
                    notices.Add(new("scan_limit", "会话较多，本次最多扫描 10000 个文件。"));
                    return Finish();
                }
                examined++;
                try
                {
                    var path = ResolveRepresentation(root, discovered);
                    var header = ReadHeader(path, token);
                    var info = new FileInfo(path);
                    var title = titles.TryGetValue(header.Id, out var indexed) && !string.IsNullOrWhiteSpace(indexed)
                        ? indexed : $"会话 {header.Id}";
                    records.Add(new(new("codex", root, Path.GetRelativePath(root, path), header.Id),
                        title.Length > 240 ? title[..240] + "…" : title,
                        header.WorkingDirectory, header.CreatedAt, new DateTimeOffset(info.LastWriteTimeUtc),
                        name == "archived_sessions", header.Version, info.Length));
                }
                catch (Exception ex) when (IsReadError(ex))
                {
                    AddNotice(notices, new("record_unreadable", "该会话暂时无法读取，已跳过。", Path.GetRelativePath(root, discovered)));
                }
            }
        }
        if (!foundStore) notices.Add(new("layout_missing", "目录中没有 sessions 或 archived_sessions；请选择 Codex 数据根目录。", root));
        return Finish();

        RecordScanResult Finish()
        {
            var groups = records.GroupBy(record => record.Locator.NativeId, StringComparer.Ordinal).ToArray();
            var segmented = groups.Count(group => group.Count() > 1);
            if (segmented > 0) AddNotice(notices, new("history_segments",
                $"{segmented} 条会话包含多个历史片段，列表已按会话合并；预览按记录时间选择最新片段，暂未拼接历史链。"));
            var combined = groups.Select(group =>
            {
                // Compression changes file timestamps. Session metadata identifies the
                // most recent segment; do not let a recompressed old prefix win.
                var latest = group.OrderByDescending(record => record.CreatedAt ?? record.UpdatedAt)
                    .ThenByDescending(record => record.UpdatedAt)
                    .ThenBy(record => record.Locator.RelativePath, StringComparer.Ordinal).First();
                return latest with
                {
                    CreatedAt = group.Min(record => record.CreatedAt),
                    SourceBytes = group.Sum(record => record.SourceBytes),
                };
            });
            return new(combined.Where(record => includeArchived || !record.IsArchived)
                .OrderByDescending(record => record.UpdatedAt)
                .ThenBy(record => record.Locator.RelativePath, StringComparer.Ordinal).ToArray(), notices.AsReadOnly(), examined);
        }
    }

    private static Dictionary<string, string> ReadTitles(string root, List<ReadNotice> notices, CancellationToken token)
    {
        var titles = new Dictionary<string, string>(StringComparer.Ordinal);
        var path = Path.Combine(root, "session_index.jsonl");
        if (!File.Exists(path)) return titles;
        try
        {
            RejectLinks(root, path);
            using var input = new JsonlFile(path, 16L * 1024 * 1024, token);
            if (input.IsLimited)
            {
                AddNotice(notices, new("index_limit", "标题索引超过预览上限，将使用会话 ID 作为标题。"));
                return titles;
            }
            var invalid = 0;
            foreach (var line in input.Lines(token))
            {
                if (string.IsNullOrWhiteSpace(line.Text) && !line.Oversized) continue;
                try
                {
                    if (line.Oversized) { invalid++; continue; }
                    using var json = JsonDocument.Parse(line.Text!);
                    var id = json.RootElement.String("id");
                    var title = json.RootElement.String("thread_name");
                    // The index is append-only. The last valid record wins, regardless of clock skew.
                    if (id.Length > 0) titles[id] = title;
                }
                catch (JsonException) { invalid++; }
            }
            if (invalid > 0) AddNotice(notices, new("index_partial", $"标题索引有 {invalid} 行未完成或无法解析，已跳过这些行。"));
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            AddNotice(notices, new("index_unreadable", "标题索引暂不可读，将使用会话 ID 作为标题。"));
        }
        return titles;
    }

    private static Header ReadHeader(string path, CancellationToken token)
    {
        using var input = new JsonlFile(path, 4L * 1024 * 1024, token);
        foreach (var line in input.Lines(token).Take(16))
        {
            if (line.Oversized || string.IsNullOrWhiteSpace(line.Text)) continue;
            try
            {
                using var json = JsonDocument.Parse(line.Text);
                var row = json.RootElement;
                if (row.String("type") != "session_meta") continue;
                var meta = row.Field("payload");
                var id = meta.String("id");
                if (id.Length == 0) throw new InvalidDataException("会话缺少 ID。");
                return new(id, meta.String("cwd"), meta.Time("timestamp") ?? row.Time("timestamp"), meta.String("cli_version"));
            }
            catch (JsonException) { }
        }
        throw new InvalidDataException("不支持的会话文件：未找到 session_meta。");
    }

    private static IEnumerable<string> EnumerateFiles(string root, string start, List<ReadNotice> notices, CancellationToken token)
    {
        var pending = new Queue<string>();
        pending.Enqueue(start);
        var visited = 0;
        while (pending.TryDequeue(out var directory))
        {
            token.ThrowIfCancellationRequested();
            if (++visited > 10_000) { AddNotice(notices, new("directory_limit", "目录数量超过扫描上限。")); yield break; }
            string[] children;
            try { RejectLinks(root, directory); children = Directory.GetFileSystemEntries(directory); }
            catch (Exception ex) when (IsReadError(ex))
            { AddNotice(notices, new("directory_unreadable", "目录不可读或包含符号链接，已跳过。", directory)); continue; }
            foreach (var child in children)
            {
                token.ThrowIfCancellationRequested();
                FileAttributes attributes;
                try { attributes = File.GetAttributes(child); }
                catch (Exception ex) when (IsReadError(ex)) { continue; }
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                { AddNotice(notices, new("link_skipped", "已跳过符号链接或目录联接。", child)); continue; }
                if ((attributes & FileAttributes.Directory) != 0) pending.Enqueue(child);
                else if (IsRolloutPath(child)) yield return child;
            }
        }
    }

    internal static string NormalizeRoot(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("未找到数据目录。");
        root = root.Trim();
        if (root == "~" || root.StartsWith("~/", StringComparison.Ordinal) || root.StartsWith("~\\", StringComparison.Ordinal))
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), root.Length > 1 ? root[2..] : "");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    }

    private static string ResolveRollout(string root, string relative)
    {
        if (Path.IsPathRooted(relative)) throw new ArgumentException("会话路径必须位于所选数据目录内。");
        var path = Path.GetFullPath(Path.Combine(root, relative));
        var prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var segments = relative.Replace('\\', '/').Split('/');
        if (!path.StartsWith(prefix, comparison) || segments.Any(segment => segment is "." or "..") ||
            segments[0] is not ("sessions" or "archived_sessions") || !IsRolloutPath(path))
            throw new ArgumentException("会话路径不在受支持的记录目录内。");
        return ResolveRepresentation(root, path);
    }

    private static bool IsRolloutPath(string path) => path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".jsonl.zst", StringComparison.OrdinalIgnoreCase);
    private static string PlainPath(string path) => path.EndsWith(".jsonl.zst", StringComparison.OrdinalIgnoreCase) ? path[..^4] : path;
    private static string ResolveRepresentation(string root, string path)
    {
        var plain = PlainPath(path);
        // Validate the representation being opened, including its directory chain.
        var selected = File.Exists(plain) ? plain : plain + ".zst";
        RejectLinks(root, selected);
        return selected;
    }

    internal static void RejectLinks(string root, string path)
    {
        for (var current = path; ; current = Path.GetDirectoryName(current)!)
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("暂不跟随符号链接或目录联接。");
            if (string.Equals(current, root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) break;
            if (Path.GetDirectoryName(current) is null) throw new IOException("路径不在数据目录内。");
        }
    }

    private static bool IsReadError(Exception exception) => exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException;
    private static void AddNotice(List<ReadNotice> notices, ReadNotice notice) { if (notices.Count < 50) notices.Add(notice); }
    private sealed record Header(string Id, string WorkingDirectory, DateTimeOffset? CreatedAt, string Version);
}
