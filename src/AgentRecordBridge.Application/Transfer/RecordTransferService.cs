using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentRecordBridge.Abstractions.Agents;
using AgentRecordBridge.Abstractions.Records;
using AgentRecordBridge.Domain.Records;
using AgentRecordBridge.Domain.Transfer;
using AgentRecordBridge.Packaging;

namespace AgentRecordBridge.Application.Transfer;

public sealed class ExportPreparation(TransferStaging staging, IReadOnlyList<RecordCapture> records) : IDisposable
{
    public IReadOnlyList<RecordCapture> Records { get; } = records;
    public void Dispose() => staging.Dispose();
}

public sealed class RecordTransferService(IEnumerable<IAgentAdapter> adapters)
{
    private readonly IReadOnlyDictionary<string, IRecordTransferAdapter> _adapters =
        adapters.OfType<IRecordTransferAdapter>().ToDictionary(a => a.Descriptor.Id, StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<string> Targets => _adapters.Keys.ToArray();
    public string DefaultRoot(string id) => Adapter(id).GetDefaultSourcePath();
    private IRecordTransferAdapter Adapter(string id) => _adapters.TryGetValue(id, out var adapter)
        ? adapter : throw new NotSupportedException("暂不支持该来源的迁移。");

    public async Task<ExportPreparation> PrepareAsync(IReadOnlyList<RecordSummary> records, IProgress<string>? progress, CancellationToken token)
    {
        if (records.Count is < 1 or > 100) throw new InvalidOperationException("请勾选 1 至 100 条记录。");
        var stage = new TransferStaging();
        try
        {
            var captures = new List<RecordCapture>();
            foreach (var record in records)
            {
                progress?.Report("正在捕获完整记录：" + record.Title);
                captures.Add(await Adapter(record.Locator.AgentId).CaptureAsync(record,
                    Path.Combine(stage.Path, captures.Count.ToString()), token).ConfigureAwait(false));
                if (Directory.EnumerateFiles(stage.Path, "*", SearchOption.AllDirectories).Sum(p => new FileInfo(p).Length) > PackageFiles.MaximumTotalBytes)
                    throw new IOException("本批次记录快照超过 4 GiB，请减少选择数量。");
            }
            return new(stage, captures);
        }
        catch { stage.Dispose(); throw; }
    }

    public Task<ImportTarget> InspectTargetAsync(string id, string root, CancellationToken token) => Adapter(id).InspectTargetAsync(root, token);

    public async Task<IReadOnlyList<ImportReceipt>> ImportAsync(AgentPackage package, string targetId, string targetRoot,
        string restoreRoot, IProgress<string>? progress, CancellationToken token)
    {
        var target = await InspectTargetAsync(targetId, targetRoot, token).ConfigureAwait(false);
        if (!target.CanImport) throw new IOException(target.Description);
        target.RequireNativeHistory(package.Records.SelectMany(r => r.Entries));
        restoreRoot = Path.GetFullPath(restoreRoot);
        PackageFiles.AssertLocalPath(restoreRoot);
        Directory.CreateDirectory(restoreRoot);
        var receipts = new List<ImportReceipt>();
        foreach (var record in package.Records)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report("正在导入：" + record.Title);
            // Source adapters can correct old display projections without touching archived bytes.
            // Fingerprint the corrected entries so old visible imports are not incorrectly skipped.
            var history = record.Entries;
            if (_adapters.TryGetValue(record.AgentId, out var sourceAdapter) && sourceAdapter is IRecordHistoryNormalizer normalizer)
                history = history.Select(normalizer.NormalizeHistoryEntry).OfType<RecordEntry>().ToArray();
            var fingerprint = Fingerprint(record with { Entries = history }, target.AgentId, target.Root, target.ConversionRevision);
            var workspace = Path.Combine(restoreRoot, "record-" + fingerprint[..24]);
            var receiptPath = Path.Combine(workspace, "import-receipt.json");
            PackageFiles.AssertLocalPath(workspace);
            if (Directory.Exists(workspace))
            {
                if (!File.Exists(receiptPath)) throw new IOException("恢复目录已存在且没有回执：" + workspace);
                if (new FileInfo(receiptPath).Length > 1024 * 1024) throw new IOException("导入回执过大。");
                var previous = JsonSerializer.Deserialize<ImportReceipt>(await File.ReadAllTextAsync(receiptPath, token), AgentPackage.Json);
                if (previous is null || previous.TargetAgent != target.AgentId || previous.TargetRoot != target.Root || previous.Workspace != workspace ||
                    previous.ConversionRevision != target.ConversionRevision)
                    throw new IOException("恢复目录内回执不匹配，请换一个恢复目录。");
                if (previous.State != "complete")
                    throw new IOException("这条记录有未完成的导入，请检查回执和目标会话后再处理：" + receiptPath);
                receipts.Add(previous with { Message = "相同记录及文件已在该位置导入，本次跳过。" });
                continue;
            }
            Directory.CreateDirectory(workspace);
            // Exclusive marker prevents competing imports into this deterministic directory.
            await using var guard = new FileStream(Path.Combine(workspace, ".import-lock"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var receipt = new ImportReceipt(package.Manifest.PackageId, record.Key, target.AgentId, target.Root,
                Guid.NewGuid().ToString(), workspace, "preparing", DateTimeOffset.UtcNow, "准备恢复文件。", target.ConversionRevision);
            await SaveReceipt(receipt, CancellationToken.None);
            try
            {
                var archive = Path.Combine(workspace, "archive");
                var files = Path.Combine(workspace, "files");
                Directory.CreateDirectory(archive);
                Directory.CreateDirectory(files);
                await File.WriteAllBytesAsync(Path.Combine(archive, "record.json"), AgentPackage.SerializeRecord(record), token);
                var mapping = new List<(PackedAsset Asset, string Path)>();
                foreach (var asset in record.Assets.Where(a => a.Blob is not null))
                {
                    token.ThrowIfCancellationRequested();
                    var path = Path.Combine(files, $"{mapping.Count + 1:D4}_" + PackageFiles.SafeName(asset.Name));
                    await CopyBlob(asset.Blob!, path);
                    mapping.Add((asset, path));
                }
                var sourceNumber = 0;
                foreach (var source in record.Sources)
                    await CopyBlob(source.Blob, Path.Combine(archive, $"{++sourceNumber:D4}_" + PackageFiles.SafeName(source.Name)));
                var paths = mapping.Select(x => new { originalPath = x.Asset.OriginalPath, originalAbsolutePath = x.Asset.SourcePath, restoredPath = x.Path }).ToArray();
                await File.WriteAllBytesAsync(Path.Combine(workspace, "file-map.json"), JsonSerializer.SerializeToUtf8Bytes(paths, AgentPackage.Json), token);
                var entries = ConvertHistory(record with { Entries = history }, mapping, workspace);
                receipt = receipt with { State = "registering", UpdatedAt = DateTimeOffset.UtcNow, Message = "文件恢复完成，正在注册目标会话。" };
                await SaveReceipt(receipt, CancellationToken.None);
                var result = await Adapter(target.AgentId).ImportAsync(new(receipt.NativeId, target.Root, workspace,
                    record.Title, record, entries), token).ConfigureAwait(false);
                receipt = receipt with { State = "complete", UpdatedAt = DateTimeOffset.UtcNow, Message = result.Message };
                await SaveReceipt(receipt, CancellationToken.None);
                receipts.Add(receipt);
            }
            catch (Exception ex)
            {
                receipt = receipt with { State = "needs-review", UpdatedAt = DateTimeOffset.UtcNow,
                    Message = (ex is OperationCanceledException ? "已取消。" : ex.Message) + " 已恢复的文件及新会话 ID 保留；请检查后处理，不自动重复注册。" };
                await SaveReceipt(receipt, CancellationToken.None);
                throw new IOException("导入未完成：" + receipt.Message + "\n回执：" + receiptPath, ex);
            }

            async Task CopyBlob(PackageBlob blob, string destination)
            {
                await using (var input = File.OpenRead(package.BlobPath(blob)))
                await using (var output = new FileStream(destination, FileMode.CreateNew))
                    await PackageFiles.CopyAsync(input, output, blob.Length, token);
                if (new FileInfo(destination).Length != blob.Length || PackageFiles.HashFile(destination) != blob.Hash)
                    throw new IOException("恢复文件校验失败：" + destination);
            }
            async Task SaveReceipt(ImportReceipt value, CancellationToken cancellation)
            {
                var temp = receiptPath + ".tmp";
                await File.WriteAllBytesAsync(temp, JsonSerializer.SerializeToUtf8Bytes(value, AgentPackage.Json), cancellation);
                File.Move(temp, receiptPath, true);
            }
        }
        return receipts;
    }

    private static IReadOnlyList<RecordEntry> ConvertHistory(PackedRecord record, List<(PackedAsset Asset, string Path)> mapping, string workspace)
    {
        var converted = new List<RecordEntry>();
        var intro = $"以下为从 {record.AgentId} 导入的历史记录。历史命令仅作为文字保留，不应自动重新执行。\n" +
            $"原工作目录：{record.OriginalWorkspace}\n恢复目录：{workspace}\n原始记录保存在 archive，路径映射见 file-map.json。\n" +
            "文件为导出时的磁盘快照；未自动恢复工程结构、系统配置、工具状态或登录信息。";
        if (record.Assets.Any(a => a.Blob is null)) intro += "\n有文件未随包迁移，详情见 archive/record.json。";
        if (mapping.Count > 0) intro += "\n\n已恢复文件：\n" + string.Join("\n", mapping.Select(x => $"- {x.Asset.OriginalPath} → [{x.Asset.Name}](<{x.Path.Replace('\\', '/') }>)"));
        converted.Add(new("migration-context", RecordEntryKind.User, record.CreatedAt, "迁移说明", intro, 0));
        foreach (var entry in record.Entries)
        {
            var text = entry.Text;
            // Rewrite only exact recorded absolute paths. Relative historical text remains unchanged;
            // the explicit mapping above is authoritative and avoids accidental substring replacements.
            foreach (var pair in mapping.OrderByDescending(x => x.Asset.SourcePath?.Length ?? 0))
                if (pair.Asset.SourcePath is { Length: > 0 } original && Path.IsPathFullyQualified(original))
                {
                    text = text.Replace(original, pair.Path, StringComparison.OrdinalIgnoreCase);
                    text = text.Replace(original.Replace('\\', '/'), pair.Path.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
                }
            // Preserve type information until the target adapter selects a native representation.
            converted.Add(entry with { Text = text });
        }
        return converted;
    }

    private static string Fingerprint(PackedRecord record, string target, string root, string conversionRevision)
    {
        var value = JsonSerializer.Serialize(new { target, root = Path.GetFullPath(root).ToUpperInvariant(),
            record.AgentId, record.NativeId, entries = record.Entries,
            sources = record.Sources.Select(s => s.Blob.Hash),
            assets = record.Assets.Select(a => new { a.OriginalPath, a.Status, hash = a.Blob?.Hash }) }, AgentPackage.Json);
        // Keep existing v1 destinations stable, but never skip an improved conversion as
        // an already completed older import. No existing target conversation is overwritten.
        if (conversionRevision != "readable-text-v1") value = conversionRevision + "\n" + value;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    }
}
