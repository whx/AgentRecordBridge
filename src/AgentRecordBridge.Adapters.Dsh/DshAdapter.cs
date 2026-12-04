using System.Text.Json;
using AgentRecordBridge.Abstractions.Records;
using AgentRecordBridge.AdapterSupport;
using AgentRecordBridge.Domain.Agents;
using AgentRecordBridge.Domain.Records;
using AgentRecordBridge.Domain.Transfer;

namespace AgentRecordBridge.Adapters.Dsh;

public sealed class DshAdapter : IRecordTransferAdapter, IRecordHistoryNormalizer
{
    private readonly IDshInstallation _installation;
    public DshAdapter() : this(new DshInstallation()) { }
    public DshAdapter(IDshInstallation installation) => _installation = installation;
    // Older packages included empty native reasoning blocks as display entries. Keep their raw
    // archive intact, but omit the placeholder before target conversion and deduplication.
    public RecordEntry? NormalizeHistoryEntry(RecordEntry entry) => DshHistory.IsEmptyReasoning(entry.Kind, entry.Text) ? null : entry;
    public AgentDescriptor Descriptor { get; } = new("dsh", "DeepSeek dsh",
        "自动读取 dsh 会话、思考摘要、工具历史和文件。",
        AgentCapabilities.ReadRecords | AgentCapabilities.ReadArchivedRecords | AgentCapabilities.ReadFileReferences |
        AgentCapabilities.ReadAssets | AgentCapabilities.ExportRecords | AgentCapabilities.ImportRecords, AdapterMaturity.Experimental);

    public string GetDefaultSourcePath() => Environment.GetEnvironmentVariable("DSH_HOME") is { Length: > 0 } configured
        ? configured : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dsh");

    public Task<RecordScanResult> ScanAsync(string sourceRoot, bool includeArchived, CancellationToken cancellationToken) => Task.Run(() =>
    {
        var root = DshStore.Root(sourceRoot);
        var records = new List<RecordSummary>(); var notices = new List<ReadNotice>(); var examined = 0;
        var archived = DshWorkspace.Archived(root, notices);
        foreach (var path in DshStore.Logs(root, cancellationToken))
        {
            if (++examined > 10000) { notices.Add(new("scan_limit", "本次最多扫描 10000 条 dsh 会话。")); break; }
            try
            {
                var log = DshHistory.Read(path, cancellationToken, headerOnly: true);
                if (log.Child || (!includeArchived && archived.Contains(log.Id))) continue;
                records.Add(new(new("dsh", root, Path.GetRelativePath(root, path), log.Id),
                    log.Title.Length > 240 ? log.Title[..240] + "…" : log.Title, log.Workspace,
                    log.Created, new FileInfo(path).LastWriteTimeUtc, archived.Contains(log.Id), "dsh JSONL v" + log.Version,
                    new FileInfo(path).Length));
                notices.AddRange(log.Preview.Notices.Take(Math.Max(0, 50 - notices.Count)));
            }
            catch (Exception ex) when (DshStore.IsReadError(ex))
            { if (notices.Count < 50) notices.Add(new("record_unreadable", "已跳过无法完整识别的 dsh 会话：" + ex.Message, Path.GetRelativePath(root, path))); }
        }
        if (examined == 0) notices.Add(new("source_missing", "未找到 dsh 会话。创建记录后刷新即可；自定义存储可在高级选项中指定数据根目录。"));
        return new RecordScanResult(records.OrderByDescending(r => r.UpdatedAt).ToArray(), notices, examined);
    }, cancellationToken);

    public Task<RecordPreview> ReadAsync(RecordLocator locator, CancellationToken cancellationToken) => Task.Run(() =>
    {
        var log = DshHistory.Read(DshStore.RecordPath(locator), cancellationToken, home: locator.SourceRoot);
        if (log.Id != locator.NativeId) throw new IOException("dsh 会话身份已变化，请刷新。");
        return log.Preview;
    }, cancellationToken);

    public Task<RecordCapture> CaptureAsync(RecordSummary record, string stagingDirectory, CancellationToken cancellationToken) => Task.Run(() =>
    {
        var source = DshStore.RecordPath(record.Locator);
        Directory.CreateDirectory(stagingDirectory);
        var snapshot = SnapshotFiles.Copy(source, Path.Combine(stagingDirectory, Path.GetFileName(source)), cancellationToken);
        var log = DshHistory.Read(snapshot, cancellationToken, full: true, home: record.Locator.SourceRoot);
        if (log.Id != record.Locator.NativeId) throw new IOException("dsh 会话身份已变化，请刷新。");
        var files = log.Preview.Files.ToList();
        EmbeddedAssets.Collect([snapshot], stagingDirectory, files, cancellationToken);
        return new RecordCapture(record with { WorkingDirectory = log.Workspace }, log.Preview.Entries, files,
            [new(Path.GetFileName(snapshot), snapshot)], log.Preview.Notices);
    }, cancellationToken);

    public Task<ImportTarget> InspectTargetAsync(string root, CancellationToken cancellationToken) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            root = DshStore.Root(root);
            var info = RequireTarget(root, cancellationToken);
            return new ImportTarget("dsh", root, true,
                $"dsh {info.Version ?? "未知版本"}：JSONL v4 和工作区结构兼容。保留原生思考块、已结束的工具卡片。请保持 dsh 关闭，导入后重新打开。",
                "dsh-native-history-v1", NativeHistorySupport.Reasoning | NativeHistorySupport.Tools);
        }
        catch (Exception ex) when (DshStore.IsReadError(ex))
        { cancellationToken.ThrowIfCancellationRequested(); return new ImportTarget("dsh", root, false, ex.Message); }
    }, cancellationToken);

    public Task<NativeImportResult> ImportAsync(NativeImportRequest request, CancellationToken cancellationToken) => Task.Run(() =>
    {
        if (!Guid.TryParseExact(request.NativeId, "D", out _)) throw new ArgumentException("导入 ID 无效。");
        var root = DshStore.Root(request.Root);
        RequireTarget(root, cancellationToken);
        SnapshotFiles.AssertLocalFile(request.Workspace);
        var compressed = DshStore.Compression(root, cancellationToken);
        var directory = Path.Combine(root, "sessions", DshStore.ProjectKey(request.Workspace), request.NativeId);
        SnapshotFiles.AssertLocalFile(directory);
        if (Directory.Exists(directory)) throw new IOException("dsh 导入身份已存在，未覆盖。");
        var registry = new DshWorkspace(root);
        var registryBytes = registry.Register(request);
        var bytes = DshWriter.Write(request);
        var stage = Path.Combine(root, ".agentrecordbridge-" + Guid.NewGuid().ToString("N"));
        var published = false; var created = false;
        try
        {
            Directory.CreateDirectory(stage);
            var staged = Path.Combine(stage, compressed ? "session.v4.jsonl.zstd" : "session.v4.jsonl");
            DshWriter.Save(staged, bytes, compressed);
            var read = DshHistory.Read(staged, cancellationToken, full: true);
            DshWriter.Verify(request, read);
            RequireTarget(root, cancellationToken);
            var destination = Path.Combine(directory, Path.GetFileName(staged));
            Directory.CreateDirectory(Path.GetDirectoryName(directory)!);
            // Exclusive directory publication also protects against two concurrent imports of the same identity.
            Directory.Move(stage, directory); created = true;
            cancellationToken.ThrowIfCancellationRequested();
            registry.Publish(registryBytes);
            published = true;
            return new NativeImportResult(request.NativeId, destination,
                "已导入 dsh，并校验思考摘要、工具记录和结束状态。重新打开 dsh 后查看；没有执行历史工具。当前验证范围为历史读取，未验证模型续聊。");
        }
        finally
        {
            if (!published && created)
            {
                foreach (var name in new[] { "session.v4.jsonl", "session.v4.jsonl.zstd" })
                    if (File.Exists(Path.Combine(directory, name))) File.Delete(Path.Combine(directory, name));
                if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
            }
            if (Directory.Exists(stage))
            {
                foreach (var file in Directory.EnumerateFiles(stage)) File.Delete(file);
                Directory.Delete(stage);
            }
        }
    }, cancellationToken);

    private DshInstallationInfo RequireTarget(string root, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Directory.Exists(root)) throw new IOException("请先启动一次 dsh，或选择已有的 dsh 数据根目录。");
        var info = _installation.Inspect();
        if (info.IsRunning) throw new IOException("请先退出 dsh 后再导入，避免运行中的工作区缓存覆盖新记录。完成后重新打开即可。");
        _ = new DshWorkspace(root);
        var versions = DshStore.Logs(root, token).Take(10001).Select(DshStore.Generation).Distinct().ToArray();
        if (versions.Any(v => v > 4)) throw new IOException("目标使用了尚未支持的 dsh 会话格式；这是数据格式检查，不是软件版本限制。");
        if (info.SessionFormat is { } format && format != 4 || info.SessionFormat is null && !versions.Contains(4))
            throw new IOException("尚不能确认目标支持 dsh JSONL v4，请使用已初始化的兼容数据目录或安装支持该格式的 dsh。");
        DshStore.Compression(root, token);
        return info;
    }
}
