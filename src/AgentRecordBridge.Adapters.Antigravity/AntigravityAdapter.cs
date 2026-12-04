using System.Text.Json;
using AgentRecordBridge.Abstractions.Records;
using AgentRecordBridge.AdapterSupport;
using AgentRecordBridge.Domain.Agents;
using AgentRecordBridge.Domain.Records;
using AgentRecordBridge.Domain.Transfer;

namespace AgentRecordBridge.Adapters.Antigravity;

public sealed class AntigravityAdapter : IRecordTransferAdapter
{
    private readonly IAntigravityNativeReader _native;
    public AntigravityAdapter() : this(new AntigravityNativeClient()) { }
    public AntigravityAdapter(IAntigravityNativeReader native) => _native = native;
    public AgentDescriptor Descriptor { get; } = new("antigravity", "Antigravity",
        "自动读取本机 Antigravity 会话、思考摘要、工具记录和文件引用。",
        AgentCapabilities.ReadRecords | AgentCapabilities.ReadArchivedRecords | AgentCapabilities.ReadFileReferences |
        AgentCapabilities.ReadAssets | AgentCapabilities.ExportRecords | AgentCapabilities.ImportRecords, AdapterMaturity.Experimental);
    public string GetDefaultSourcePath() => AntigravityPaths.DefaultRoot();

    public Task<RecordScanResult> ScanAsync(string sourceRoot, bool includeArchived, CancellationToken cancellationToken) => Task.Run(() =>
    {
        var notices = new List<ReadNotice>(); var records = new List<RecordSummary>(); var examined = 0;
        foreach (var root in AntigravityPaths.Stores(sourceRoot))
        {
            cancellationToken.ThrowIfCancellationRequested();
            SnapshotFiles.AssertLocalFile(root);
            var directory = Path.Combine(root, "conversations");
            if (!Directory.Exists(directory)) continue;
            StorePaths.RejectLinks(root, directory);
            var index = AntigravityStore.ReadIndex(root, notices, cancellationToken);
            foreach (var path in Directory.EnumerateFiles(directory).Where(p => Path.GetExtension(p) is ".db" or ".pb").Take(20001)
                .OrderBy(p => p.EndsWith(".db", StringComparison.Ordinal) ? 0 : 1))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++examined > 10000) { notices.Add(new("scan_limit", "本次最多扫描 10000 个 Antigravity 正文文件。")); return Finish(); }
                var id = Path.GetFileNameWithoutExtension(path);
                if (!Guid.TryParseExact(id, "D", out _)) continue;
                if (path.EndsWith(".pb", StringComparison.Ordinal) && File.Exists(Path.Combine(directory, id + ".db"))) continue;
                try
                {
                    StorePaths.RejectLinks(root, path);
                    var info = new FileInfo(path);
                    var summary = index.GetValueOrDefault(id);
                    if (summary?.Child == true || (summary?.Archived == true && !includeArchived)) continue;
                    var title = summary?.Title;
                    if (string.IsNullOrWhiteSpace(title)) title = "会话 " + id;
                    records.Add(new(new("antigravity", root, Path.GetRelativePath(root, path), id), title.Length > 240 ? title[..240] + "…" : title,
                        summary?.Workspace ?? "", summary?.Created, summary?.Updated ?? new DateTimeOffset(info.LastWriteTimeUtc),
                        summary?.Archived == true, "Antigravity " + (path.EndsWith(".db", StringComparison.Ordinal) ? "SQLite" : "Protobuf") + " / 原生读取", info.Length));
                }
                catch (Exception ex) when (AntigravityStore.IsReadError(ex))
                { if (notices.Count < 50) notices.Add(new("record_unreadable", "已跳过不可读的 Antigravity 记录。", Path.GetFileName(path))); }
            }
        }
        return Finish();
        RecordScanResult Finish()
        {
            if (records.Count == 0 && notices.Count == 0) notices.Add(new("source_missing", "未找到 Antigravity 本地会话。使用软件创建记录后，点击刷新即可。"));
            return new(records.OrderByDescending(r => r.UpdatedAt).ToArray(), notices, examined);
        }
    }, cancellationToken);

    public async Task<RecordPreview> ReadAsync(RecordLocator locator, CancellationToken cancellationToken)
    {
        var source = AntigravityPaths.RecordPath(locator);
        using var scratch = new AntigravityScratch();
        var snapshot = await Task.Run(() => AntigravityStore.Snapshot(source, Path.Combine(scratch.Path, Path.GetFileName(source)), cancellationToken), cancellationToken).ConfigureAwait(false);
        var history = await _native.ReadAsync(snapshot, locator.NativeId, null, cancellationToken).ConfigureAwait(false);
        var workspace = NativeWorkspace(history);
        var result = AntigravityHistory.Project(history, workspace, null, new FileInfo(snapshot).Length, false, cancellationToken);
        return result with { Files = MergeFiles(result.Files, ArtifactFiles(locator.SourceRoot, locator.NativeId, cancellationToken)) };
    }

    public async Task<RecordCapture> CaptureAsync(RecordSummary record, string stagingDirectory, CancellationToken cancellationToken)
    {
        var source = AntigravityPaths.RecordPath(record.Locator);
        Directory.CreateDirectory(stagingDirectory);
        var snapshot = await Task.Run(() => AntigravityStore.Snapshot(source, Path.Combine(stagingDirectory, Path.GetFileName(source)), cancellationToken), cancellationToken).ConfigureAwait(false);
        var history = await _native.ReadAsync(snapshot, record.Locator.NativeId, null, cancellationToken).ConfigureAwait(false);
        var workspace = NativeWorkspace(history);
        var projected = AntigravityHistory.Project(history, workspace, stagingDirectory, new FileInfo(snapshot).Length, true, cancellationToken);
        var sources = new List<CapturedSource> { new(Path.GetFileName(snapshot), snapshot) };
        var annotations = Path.Combine(record.Locator.SourceRoot, "annotations", record.Locator.NativeId + ".pbtxt");
        if (File.Exists(annotations)) sources.Add(new("annotations.pbtxt", SnapshotFiles.Copy(annotations, Path.Combine(stagingDirectory, "annotations.pbtxt"), cancellationToken, 1024 * 1024)));
        return new(record with { WorkingDirectory = workspace, ProducerVersion = "Antigravity " + history.Version }, projected.Entries,
            MergeFiles(projected.Files, ArtifactFiles(record.Locator.SourceRoot, record.Locator.NativeId, cancellationToken)), sources, projected.Notices);
    }

    public async Task<ImportTarget> InspectTargetAsync(string root, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            root = AntigravityPaths.Target(root);
            AntigravitySummaryCache.RequireOffline(root, cancellationToken);
            using var scratch = new AntigravityScratch();
            var index = AntigravityStore.Snapshot(Path.Combine(root, "conversation_summaries.db"), Path.Combine(scratch.Path, "index.db"), cancellationToken);
            using (var db = AntigravityStore.Open(index)) AntigravityStore.ValidateIndex(db);
            var id = Guid.NewGuid().ToString();
            RecordEntry[] entries = [new("u", RecordEntryKind.User, null, "用户", "AgentRecordBridge synthetic compatibility probe", 1),
                new("r", RecordEntryKind.Reasoning, null, "思考摘要", "synthetic display summary", 2),
                new("t", RecordEntryKind.Tool, null, "synthetic history", "not executed", 3)];
            var packed = new PackedRecord("probe", "antigravity", id, "AgentRecordBridge probe", scratch.Path, "synthetic", null, DateTimeOffset.UtcNow, entries, [], [], []);
            var request = new NativeImportRequest(id, root, scratch.Path, packed.Title, packed, entries);
            var path = Path.Combine(scratch.Path, id + ".db");
            AntigravityWriter.Write(path, request, cancellationToken);
            var native = await _native.ReadAsync(path, id, request.Title, cancellationToken).ConfigureAwait(false);
            AntigravityWriter.Verify(request, native);
            return new("antigravity", root, true,
                $"Antigravity {native.Version} 原生读取与索引结构检查通过。思考摘要和工具历史保留为原生类型。目标：{root}。请保持 Antigravity 关闭，完成后重新打开。",
                "antigravity-native-history-v1", NativeHistorySupport.Reasoning | NativeHistorySupport.Tools);
        }
        catch (Exception ex) when (AntigravityStore.IsReadError(ex) || ex is HttpRequestException or System.ComponentModel.Win32Exception)
        { cancellationToken.ThrowIfCancellationRequested(); return new("antigravity", root, false, ex.Message); }
    }

    public async Task<NativeImportResult> ImportAsync(NativeImportRequest request, CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(request.NativeId, "D", out _)) throw new ArgumentException("导入 ID 无效。");
        var root = AntigravityPaths.Target(request.Root);
        AntigravitySummaryCache.RequireOffline(root, cancellationToken);
        SnapshotFiles.AssertLocalFile(root); SnapshotFiles.AssertLocalFile(request.Workspace);
        var conversations = Path.Combine(root, "conversations");
        var annotations = Path.Combine(root, "annotations");
        var path = Path.Combine(conversations, request.NativeId + ".db");
        var note = Path.Combine(annotations, request.NativeId + ".pbtxt");
        SnapshotFiles.AssertLocalFile(path); SnapshotFiles.AssertLocalFile(note);
        if (File.Exists(path) || File.Exists(note) || File.Exists(Path.ChangeExtension(path, ".pb"))) throw new IOException("Antigravity 导入身份已存在，未覆盖。");
        using var scratch = new AntigravityScratch();
        var staged = Path.Combine(scratch.Path, request.NativeId + ".db");
        AntigravityWriter.Write(staged, request, cancellationToken);
        var history = await _native.ReadAsync(staged, request.NativeId, request.Title, cancellationToken).ConfigureAwait(false);
        AntigravityWriter.Verify(request, history);
        var summaryCache = new AntigravitySummaryCache(root, request.NativeId, history.Summary);
        cancellationToken.ThrowIfCancellationRequested();
        using var db = AntigravityStore.Open(Path.Combine(root, "conversation_summaries.db"), write: true);
        AntigravityStore.ValidateIndex(db);
        using var transaction = db.BeginTransaction();
        var bodyCreated = false; var noteCreated = false; var committed = false;
        try
        {
            Directory.CreateDirectory(conversations); Directory.CreateDirectory(annotations);
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var input = File.OpenRead(staged))
            { bodyCreated = true; SnapshotFiles.CopyBytes(input, output, input.Length, cancellationToken); output.Flush(true); }
            using (var output = new FileStream(note, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                noteCreated = true;
                var text = System.Text.Encoding.UTF8.GetBytes("title: " + JsonSerializer.Serialize(request.Title) + "\n");
                output.Write(text); output.Flush(true);
            }
            AntigravityWriter.Register(db, transaction, request, history);
            AntigravitySummaryCache.RequireOffline(root, cancellationToken);
            summaryCache.Publish();
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit(); committed = true;
            return new(request.NativeId, path, $"已导入 Antigravity，并通过 {history.Version} 原生服务对思考摘要、工具历史和关闭状态的回读校验。重启 Antigravity 后查看；未发送模型请求或执行历史命令。");
        }
        finally
        {
            if (!committed)
            {
                transaction.Rollback();
                summaryCache.Rollback();
                if (bodyCreated) File.Delete(path);
                if (noteCreated) File.Delete(note);
            }
        }
    }

    private static string NativeWorkspace(AntigravityNativeHistory history) => AntigravityStore.LocalWorkspace(
        history.Metadata.Array("workspaces").Select(w => w.Text("workspaceFolderAbsoluteUri")).FirstOrDefault() ??
        history.Metadata.Array("workspaceUris").FirstOrDefault(e => e.ValueKind == JsonValueKind.String).ToString());

    private static IReadOnlyList<FileReference> ArtifactFiles(string root, string id, CancellationToken token)
    {
        var directory = Path.Combine(root, "brain", id);
        if (!Directory.Exists(directory)) return [];
        var references = new List<FileReference>();
        var count = 0;
        Visit(directory, 0);
        return references;
        void Visit(string folder, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth > 32) throw new IOException("Antigravity 产物目录嵌套过深。");
            StorePaths.RejectLinks(root, folder);
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                token.ThrowIfCancellationRequested();
                if (++count > 10000) throw new IOException("Antigravity 产物文件过多。");
                StorePaths.RejectLinks(root, entry);
                if (Directory.Exists(entry)) Visit(entry, depth + 1);
                else if (!entry.EndsWith(".metadata.json", StringComparison.Ordinal) && !entry.EndsWith(".pbtxt", StringComparison.Ordinal))
                    references.Add(new(entry, entry, FileReferenceKind.ChangedFile, FileAvailability.Present, 0));
            }
        }
    }

    private static IReadOnlyList<FileReference> MergeFiles(IReadOnlyList<FileReference> first, IReadOnlyList<FileReference> second) =>
        first.Concat(second).DistinctBy(f => f.LocalPath ?? f.OriginalPath,
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
}
