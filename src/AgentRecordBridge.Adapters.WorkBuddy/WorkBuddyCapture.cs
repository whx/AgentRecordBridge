using AgentRecordBridge.AdapterSupport;
using AgentRecordBridge.Domain.Records;
using AgentRecordBridge.Domain.Transfer;

namespace AgentRecordBridge.Adapters.WorkBuddy;

public sealed partial class WorkBuddyAdapter
{
    public async Task<RecordCapture> CaptureAsync(RecordSummary record, string stagingDirectory, CancellationToken cancellationToken)
    {
        // Reuse locator/deletion/identity validation before taking the complete capture.
        await ReadAsync(record.Locator, cancellationToken).ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var token = cancellationToken;
            var root = StorePaths.NormalizeRoot(record.Locator.SourceRoot);
            Directory.CreateDirectory(stagingDirectory);
            var sources = new List<CapturedSource>();
            long capturedBytes = 0;
            var sourcePath = Path.Combine(root, record.Locator.RelativePath);
            var body = Copy(sourcePath, record.Locator.NativeId + ".jsonl");
            foreach (var folder in new[] { "artifact-index", "changes-index" })
            {
                var path = Path.Combine(root, folder, record.Locator.NativeId + ".json");
                if (File.Exists(path)) Copy(path, folder + "/" + record.Locator.NativeId + ".json");
            }
            foreach (var directory in new[] {
                Path.Combine(Path.GetDirectoryName(sourcePath)!, record.Locator.NativeId),
                Path.Combine(root, "file-history", record.Locator.NativeId) })
                if (Directory.Exists(directory)) CopyDirectory(directory);
            var header = SessionHeader.Read(body, token);
            if (header.Id != record.Locator.NativeId) throw new IOException("会话身份已变化。");
            var projection = SessionPreview.Read(stagingDirectory, body, header, record.WorkingDirectory, [], token, full: true);
            SnapshotFiles.RequireComplete(projection.Notices);
            var files = projection.Files.ToList();
            EmbeddedAssets.Collect([body], stagingDirectory, files, token);
            return new RecordCapture(record, projection.Entries, files, sources, projection.Notices);

            string Copy(string source, string relative)
            {
                StorePaths.RejectLinks(root, source);
                if (sources.Count >= 2000) throw new IOException("会话附属文件超过 2000 个上限。");
                var target = SnapshotFiles.Copy(source, Path.Combine(stagingDirectory, relative), token);
                capturedBytes += new FileInfo(target).Length;
                if (capturedBytes > SnapshotFiles.MaximumBytes) throw new IOException("会话及附属记录超过 256 MiB 上限。");
                sources.Add(new(relative.Replace('\\', '/'), target));
                return target;
            }
            void CopyDirectory(string directory)
            {
                StorePaths.RejectLinks(root, directory);
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    token.ThrowIfCancellationRequested();
                    StorePaths.RejectLinks(root, entry);
                    if (Directory.Exists(entry)) CopyDirectory(entry);
                    else Copy(entry, "related/" + Path.GetRelativePath(root, entry));
                }
            }
        }, cancellationToken).ConfigureAwait(false);
    }
}
