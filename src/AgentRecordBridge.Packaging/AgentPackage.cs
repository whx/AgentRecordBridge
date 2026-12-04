using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using AgentRecordBridge.Domain.Records;
using AgentRecordBridge.Domain.Transfer;
using AgentRecordBridge.Packaging.Wire;

namespace AgentRecordBridge.Packaging;

/// <summary>Version 1: a small manifest and content-addressed blobs. Never extracts archive paths.</summary>
public sealed class AgentPackage : IDisposable
{
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web) { MaxDepth = 64 };
    private readonly TransferStaging _stage;
    public PackageManifest Manifest { get; }
    public IReadOnlyList<PackedRecord> Records { get; }
    private AgentPackage(TransferStaging stage, PackageManifest manifest, IReadOnlyList<PackedRecord> records)
        => (_stage, Manifest, Records) = (stage, manifest, records);
    public string BlobPath(PackageBlob blob) => System.IO.Path.Combine(_stage.Path, blob.Hash);
    public void Dispose() => _stage.Dispose();
    public static byte[] SerializeRecord(PackedRecord record) => JsonSerializer.SerializeToUtf8Bytes(V1Wire.Record.From(record), Json);

    public static async Task WriteAsync(IReadOnlyList<RecordCapture> records, ISet<string> includedFiles,
        string destination, IProgress<string>? progress, CancellationToken token)
    {
        if (records.Count is < 1 or > 100) throw new InvalidDataException("每个迁移包支持 1 至 100 条记录。");
        destination = System.IO.Path.GetFullPath(destination);
        PackageFiles.AssertLocalPath(destination);
        if (File.Exists(destination)) throw new IOException("目标文件已存在，请选择新名称。");
        using var stage = new TransferStaging();
        var blobs = new Dictionary<string, PackageBlob>(StringComparer.Ordinal);
        var recordBlobs = new List<PackageBlob>();
        long total = 0;
        foreach (var capture in records)
        {
            token.ThrowIfCancellationRequested();
            progress?.Report("正在打包：" + capture.Source.Title);
            var sources = new List<PackedSource>();
            foreach (var source in capture.Sources)
                sources.Add(new(source.Name, await AddFile(source.SnapshotPath).ConfigureAwait(false)));
            var assets = new List<PackedAsset>();
            foreach (var file in capture.Files)
            {
                PackageBlob? blob = null;
                var status = file.Availability.ToString();
                if (file.Availability == FileAvailability.Present && file.LocalPath is not null)
                {
                    if (includedFiles.Contains(file.LocalPath))
                    {
                        blob = await AddFile(file.LocalPath).ConfigureAwait(false);
                        status = "CurrentSnapshot";
                    }
                    else status = "Excluded";
                }
                assets.Add(new(file.OriginalPath, file.LocalPath, PackageFiles.SafeName(file.LocalPath ?? file.OriginalPath), file.Kind, status, blob));
            }
            var summary = capture.Source;
            var doc = new PackedRecord(Guid.NewGuid().ToString("N"), summary.Locator.AgentId, summary.Locator.NativeId,
                summary.Title, summary.WorkingDirectory, summary.ProducerVersion, summary.CreatedAt, summary.UpdatedAt,
                capture.Entries, assets, sources, capture.Notices);
            var path = System.IO.Path.Combine(stage.Path, Guid.NewGuid() + ".json");
            await File.WriteAllBytesAsync(path, SerializeRecord(doc), token).ConfigureAwait(false);
            if (new FileInfo(path).Length > 128L * 1024 * 1024) throw new InvalidDataException("标准记录超过 128 MiB 上限。");
            recordBlobs.Add(await AddFile(path).ConfigureAwait(false));
        }
        var manifest = new PackageManifest(1, Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, recordBlobs, blobs.Values.ToArray());
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
                {
                    await using (var entry = zip.CreateEntry("manifest.json").Open())
                        await JsonSerializer.SerializeAsync(entry, V1Wire.Manifest.From(manifest), Json, token).ConfigureAwait(false);
                    foreach (var blob in blobs.Values)
                    {
                        token.ThrowIfCancellationRequested();
                        await using var input = File.OpenRead(System.IO.Path.Combine(stage.Path, blob.Hash));
                        await using var entry = zip.CreateEntry("blobs/" + blob.Hash, CompressionLevel.Fastest).Open();
                        await PackageFiles.CopyAsync(input, entry, blob.Length, token).ConfigureAwait(false);
                    }
                }
                output.Flush(true);
            }
            progress?.Report("正在校验迁移包…");
            using var verified = await OpenAsync(temporary, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }

        async Task<PackageBlob> AddFile(string path)
        {
            PackageFiles.AssertLocalPath(path);
            // A Windows read share rejects a concurrently opened writer. Never package a torn asset.
            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length > PackageFiles.MaximumBlobBytes) throw new InvalidDataException("单个文件超过 1 GiB：" + path);
            var temp = System.IO.Path.Combine(stage.Path, Guid.NewGuid() + ".blob");
            await using (var output = new FileStream(temp, FileMode.CreateNew))
                await PackageFiles.CopyAsync(input, output, PackageFiles.MaximumBlobBytes, token).ConfigureAwait(false);
            var hash = PackageFiles.HashFile(temp);
            if (blobs.TryGetValue(hash, out var existing)) { File.Delete(temp); return existing; }
            var blob = new PackageBlob(hash, new FileInfo(temp).Length);
            total += blob.Length;
            if (total > PackageFiles.MaximumTotalBytes || blobs.Count >= 20_000) throw new InvalidDataException("迁移包超过 4 GiB 或 20000 个文件上限。");
            File.Move(temp, System.IO.Path.Combine(stage.Path, hash));
            blobs.Add(hash, blob);
            return blob;
        }
    }

    public static async Task<AgentPackage> OpenAsync(string path, CancellationToken token)
    {
        PackageFiles.AssertLocalPath(path);
        var stage = new TransferStaging();
        try
        {
            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length > PackageFiles.MaximumTotalBytes + 32 * 1024 * 1024) throw new InvalidDataException("迁移包过大。");
            using var zip = new ZipArchive(input, ZipArchiveMode.Read);
            if (zip.Entries.Count is < 2 or > 20_001) throw new InvalidDataException("迁移包文件数量不正确。");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries)
            {
                if (!names.Add(entry.FullName) || (entry.FullName != "manifest.json" &&
                    !(entry.FullName.StartsWith("blobs/", StringComparison.Ordinal) && IsHash(entry.FullName[6..]))))
                    throw new InvalidDataException("迁移包含有重复或非法路径。");
                if (((entry.ExternalAttributes >> 16) & 0xF000) is 0xA000 or 0x4000)
                    throw new InvalidDataException("迁移包不允许链接或目录项。");
            }
            var manifestEntry = zip.GetEntry("manifest.json") ?? throw new InvalidDataException("缺少清单。");
            if (manifestEntry.Length > 4 * 1024 * 1024) throw new InvalidDataException("清单过大。");
            PackageManifest manifest;
            await using (var stream = manifestEntry.Open())
            {
                using var bounded = new MemoryStream();
                await PackageFiles.CopyAsync(stream, bounded, 4 * 1024 * 1024, token).ConfigureAwait(false);
                bounded.Position = 0;
                manifest = (await JsonSerializer.DeserializeAsync<V1Wire.Manifest>(bounded, Json, token).ConfigureAwait(false)
                    ?? throw new InvalidDataException("清单为空。")).Model();
            }
            if (manifest.FormatVersion != 1 || !Guid.TryParseExact(manifest.PackageId, "N", out _) ||
                manifest.Records is null || manifest.Blobs is null || manifest.Records.Count is < 1 or > 100 ||
                manifest.Blobs.Count != zip.Entries.Count - 1)
                throw new InvalidDataException("迁移包版本或结构不受支持。");
            var expected = new Dictionary<string, PackageBlob>(StringComparer.Ordinal);
            long total = 0;
            foreach (var blob in manifest.Blobs)
            {
                if (blob is null || !IsHash(blob.Hash) || blob.Length < 0 || blob.Length > PackageFiles.MaximumBlobBytes ||
                    !expected.TryAdd(blob.Hash, blob) || (total += blob.Length) > PackageFiles.MaximumTotalBytes)
                    throw new InvalidDataException("文件清单不合法或超出限额。");
                var entry = zip.GetEntry("blobs/" + blob.Hash) ?? throw new InvalidDataException("缺少文件：" + blob.Hash);
                if (entry.Length != blob.Length) throw new InvalidDataException("文件长度不匹配。");
                var target = System.IO.Path.Combine(stage.Path, blob.Hash);
                await using (var output = new FileStream(target, FileMode.CreateNew))
                await using (var content = entry.Open())
                    await PackageFiles.CopyAsync(content, output, blob.Length, token).ConfigureAwait(false);
                if (new FileInfo(target).Length != blob.Length || PackageFiles.HashFile(target) != blob.Hash)
                    throw new InvalidDataException("文件校验失败，迁移包可能已损坏。");
            }
            var records = new List<PackedRecord>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var reference in manifest.Records)
            {
                RequireBlob(reference);
                if (reference.Length > 128L * 1024 * 1024) throw new InvalidDataException("记录文件过大。");
                await using var content = File.OpenRead(System.IO.Path.Combine(stage.Path, reference.Hash));
                var record = (await JsonSerializer.DeserializeAsync<V1Wire.Record>(content, Json, token).ConfigureAwait(false)
                    ?? throw new InvalidDataException("记录为空。")).Model();
                if (!Guid.TryParseExact(record.Key, "N", out _) || !keys.Add(record.Key) || record.Title is null ||
                    record.Title.Length > 10_000 || record.AgentId is null || record.NativeId is null ||
                    record.OriginalWorkspace is null || record.ProducerVersion is null || record.Entries is null ||
                    record.Assets is null || record.Sources is null || record.Notices is null ||
                    record.Entries.Count > 100_000 || record.Assets.Count > 10_000 || record.Sources.Count > 2000)
                    throw new InvalidDataException("记录元数据无效。");
                long characters = 0;
                foreach (var entry in record.Entries)
                    if (entry is null || entry.Text is null || entry.Label is null || !Enum.IsDefined(entry.Kind) ||
                        (characters += entry.Text.Length) > 64_000_000) throw new InvalidDataException("消息内容无效或过大。");
                foreach (var asset in record.Assets)
                {
                    if (asset is null || asset.OriginalPath is null || asset.Name is null || asset.Status is null || !Enum.IsDefined(asset.Kind))
                        throw new InvalidDataException("文件元数据无效。");
                    if (asset.Blob is not null) RequireBlob(asset.Blob);
                }
                foreach (var source in record.Sources)
                {
                    if (source is null || source.Name is null) throw new InvalidDataException("原始记录元数据无效。");
                    RequireBlob(source.Blob);
                }
                records.Add(record);
            }
            return new(stage, manifest, records);

            void RequireBlob(PackageBlob? blob)
            {
                if (blob is null || !IsHash(blob.Hash) || !expected.TryGetValue(blob.Hash, out var actual) || actual.Length != blob.Length)
                    throw new InvalidDataException("记录引用了清单外的文件。");
            }
        }
        catch { stage.Dispose(); throw; }
    }

    private static bool IsHash(string? hash) => hash is { Length: 64 } && hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
