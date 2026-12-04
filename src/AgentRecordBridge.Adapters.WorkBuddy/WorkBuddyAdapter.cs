using System.Text.Json;
using AgentRecordBridge.Abstractions.Records;
using AgentRecordBridge.AdapterSupport;
using AgentRecordBridge.Domain.Agents;
using AgentRecordBridge.Domain.Records;

namespace AgentRecordBridge.Adapters.WorkBuddy;

public sealed partial class WorkBuddyAdapter : IRecordTransferAdapter, IRecordHistoryNormalizer
{
    public RecordEntry NormalizeHistoryEntry(RecordEntry entry) => entry.Kind == RecordEntryKind.User
        ? entry with { Text = UserMessageEnvelope.Project(entry.Text) } : entry;

    public AgentDescriptor Descriptor { get; } = new(
        "workbuddy", "WorkBuddy", "自动读取本机 WorkBuddy 会话、思考摘要、工具记录和文件引用。",
        AgentCapabilities.ReadRecords | AgentCapabilities.ReadFileReferences | AgentCapabilities.ReadAssets |
        AgentCapabilities.ExportRecords | AgentCapabilities.ImportRecords, AdapterMaturity.Experimental);

    public string GetDefaultSourcePath() => Environment.GetEnvironmentVariable("WORKBUDDY_CONFIG_DIR") is { Length: > 0 } configured
        ? configured : Environment.GetEnvironmentVariable("CODEBUDDY_CONFIG_DIR") is { Length: > 0 } legacy
        ? legacy : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".workbuddy");

    public Task<RecordScanResult> ScanAsync(string sourceRoot, bool includeArchived, CancellationToken cancellationToken) =>
        Task.Run(() => Scan(sourceRoot, cancellationToken), cancellationToken);

    public Task<RecordPreview> ReadAsync(RecordLocator locator, CancellationToken cancellationToken) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(locator.AgentId, Descriptor.Id, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("记录不属于 WorkBuddy。");
        var root = StorePaths.NormalizeRoot(locator.SourceRoot);
        var parts = locator.RelativePath.Replace('\\', '/').Split('/');
        if (Path.IsPathRooted(locator.RelativePath) || parts.Length != 3 || parts[0] != "projects" ||
            parts.Any(part => part is "." or ".." or "") || !StorePaths.IsSafeId(locator.NativeId) ||
            parts[2] != locator.NativeId + ".jsonl")
            throw new ArgumentException("会话路径不在支持的 WorkBuddy 项目记录目录内。");
        var path = Path.GetFullPath(Path.Combine(root, locator.RelativePath));
        StorePaths.RejectLinks(root, path);
        var header = SessionHeader.Read(path, cancellationToken);
        if (header.Id != locator.NativeId) throw new IOException("会话身份已变化，请刷新。");
        var notices = new List<ReadNotice>();
        var index = SessionIndex.Read(root, notices, cancellationToken);
        var indexed = index?.GetValueOrDefault(header.Id);
        if (indexed?.Deleted == true) throw new IOException("此会话已被 WorkBuddy 标记删除，请刷新列表。");
        return SessionPreview.Read(root, path, header, indexed?.Cwd, notices, cancellationToken);
    }, cancellationToken);

    private static RecordScanResult Scan(string sourceRoot, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var root = StorePaths.NormalizeRoot(sourceRoot);
        var notices = new List<ReadNotice>();
        var records = new List<RecordSummary>();
        var examined = 0;
        if (!Directory.Exists(root))
            return new([], [new("source_missing", "没有找到 WorkBuddy 数据目录。安装并使用 WorkBuddy 后，点击刷新即可。")], 0);
        StorePaths.RejectLinks(root, root);
        var index = SessionIndex.Read(root, notices, token);
        var projects = Path.Combine(root, "projects");
        if (!Directory.Exists(projects))
            return new([], [.. notices, new("layout_missing", "未找到 WorkBuddy projects 正文目录；云端会话暂不支持读取。")], 0);
        StorePaths.RejectLinks(root, projects);
        var directories = 0;
        foreach (var directory in Directory.EnumerateDirectories(projects))
        {
            token.ThrowIfCancellationRequested();
            if (++directories > 10000) { Notice("scan_limit", "项目目录超过本次扫描上限。"); break; }
            string[] files;
            try
            {
                StorePaths.RejectLinks(root, directory);
                // Nested subagent logs and file-rollback ledgers are not main conversations.
                files = Directory.EnumerateFiles(directory, "*.jsonl", SearchOption.TopDirectoryOnly).Take(10001).ToArray();
            }
            catch (Exception ex) when (IsReadError(ex)) { Notice("directory_unreadable", "已跳过不可读或链接目录。"); continue; }
            foreach (var path in files)
            {
                token.ThrowIfCancellationRequested();
                if (examined >= 10000) { Notice("scan_limit", "会话较多，本次最多扫描 10000 个正文文件。"); return Finish(); }
                examined++;
                try
                {
                    StorePaths.RejectLinks(root, path);
                    var header = SessionHeader.Read(path, token);
                    var indexed = index?.GetValueOrDefault(header.Id);
                    if (indexed?.Deleted == true) continue;
                    var info = new FileInfo(path);
                    var title = !string.IsNullOrWhiteSpace(indexed?.Title) ? indexed.Title : header.Title;
                    if (string.IsNullOrWhiteSpace(title)) title = $"会话 {header.Id}";
                    records.Add(new(new("workbuddy", root, Path.GetRelativePath(root, path), header.Id),
                        title.Length > 240 ? title[..240] + "…" : title,
                        indexed?.Cwd ?? header.Cwd, indexed?.Created ?? header.Created,
                        indexed?.Updated ?? new DateTimeOffset(info.LastWriteTimeUtc), false, "WorkBuddy JSONL", info.Length));
                }
                catch (Exception ex) when (IsReadError(ex)) { Notice("record_unreadable", "某个 WorkBuddy 正文不可读或身份不匹配，已跳过。", Path.GetRelativePath(root, path)); }
            }
        }
        return Finish();

        void Notice(string code, string message, string? source = null) { if (notices.Count < 50) notices.Add(new(code, message, source)); }
        RecordScanResult Finish()
        {
            var unique = records.GroupBy(record => record.Locator.NativeId, StringComparer.Ordinal)
                .Select(group => group.OrderByDescending(record => File.GetLastWriteTimeUtc(Path.Combine(root, record.Locator.RelativePath)))
                    .ThenBy(record => record.Locator.RelativePath, StringComparer.Ordinal).First())
                .OrderByDescending(record => record.UpdatedAt).ToArray();
            if (unique.Length < records.Count) Notice("duplicate_sessions", "同一会话的多个本地副本已合并，预览最近写入的正文。");
            var present = unique.Select(record => record.Locator.NativeId).ToHashSet(StringComparer.Ordinal);
            var missing = index?.Values.Count(session => !session.Deleted && !present.Contains(session.Id)) ?? 0;
            if (missing > 0) Notice("body_missing", $"索引中有 {missing} 条未删除会话没有可读取的本地正文，暂未列入列表。");
            return new(unique, notices.AsReadOnly(), examined);
        }
    }

    internal static bool IsReadError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException;
}
