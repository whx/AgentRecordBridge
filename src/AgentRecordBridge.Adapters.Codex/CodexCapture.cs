using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentRecordBridge.AdapterSupport;
using AgentRecordBridge.Domain.Records;
using AgentRecordBridge.Domain.Transfer;

namespace AgentRecordBridge.Adapters.Codex;

public sealed partial class CodexAdapter
{
    public Task<RecordCapture> CaptureAsync(RecordSummary record, string stagingDirectory, CancellationToken cancellationToken) =>
        Task.Run(() => Capture(record, stagingDirectory, cancellationToken), cancellationToken);

    private static RecordCapture Capture(RecordSummary record, string stage, CancellationToken token)
    {
        if (record.Locator.AgentId != "codex") throw new ArgumentException("来源不是 Codex。");
        var root = NormalizeRoot(record.Locator.SourceRoot);
        var head = ResolveRollout(root, record.Locator.RelativePath);
        if (ReadHeader(head, token).Id != record.Locator.NativeId) throw new IOException("会话身份已变化。");
        Directory.CreateDirectory(stage);
        var sources = new List<CapturedSource>();
        var segments = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        Visit(head, null);
        var combined = Path.Combine(stage, "combined.jsonl");
        using (var output = new StreamWriter(combined, false, new UTF8Encoding(false)))
            foreach (var segment in segments)
            {
                using var input = new JsonlFile(segment, SnapshotFiles.MaximumBytes, token, 32_000_000);
                foreach (var line in input.Lines(token))
                {
                    token.ThrowIfCancellationRequested();
                    if (line.Oversized) throw new InvalidDataException("历史事件超过单行大小上限。");
                    if (string.IsNullOrWhiteSpace(line.Text)) continue;
                    var json = JsonNode.Parse(line.Text) ?? throw new InvalidDataException("空历史事件。");
                    if ((string?)json["type"] == "session_meta")
                    {
                        json["payload"]!["id"] = record.Locator.NativeId;
                        json["payload"]!.AsObject().Remove("history_base");
                    }
                    output.WriteLine(json.ToJsonString());
                }
            }
        var projection = RolloutPreview.Read(combined, record.Locator.NativeId, record.WorkingDirectory, token, full: true);
        SnapshotFiles.RequireComplete(projection.Notices);
        var files = projection.Files.ToList();
        EmbeddedAssets.Collect(segments, stage, files, token);
        return new(record, projection.Entries, files, sources, projection.Notices);

        void Visit(string path, long? prefix)
        {
            token.ThrowIfCancellationRequested();
            if (seen.Count >= 64 || !seen.Add(path)) throw new InvalidDataException("历史引用存在循环或超过 64 层。");
            var number = seen.Count;
            var snapshot = SnapshotFiles.Copy(path, Path.Combine(stage, $"capture-{number}" + (path.EndsWith(".zst") ? ".jsonl.zst" : ".jsonl")), token);
            var decoded = SnapshotFiles.Decode(snapshot, Path.Combine(stage, $"segment-{number}.jsonl"), token, prefix);
            if (prefix.HasValue) File.Delete(snapshot);
            total += new FileInfo(decoded).Length;
            if (total > SnapshotFiles.MaximumBytes) throw new InvalidDataException("完整历史链超过 256 MiB 上限。");
            using (var input = new JsonlFile(decoded, SnapshotFiles.MaximumBytes, token, 32_000_000))
            {
                var first = input.Lines(token).FirstOrDefault()?.Text ?? throw new InvalidDataException("会话首行为空或超过限制。");
                using var json = JsonDocument.Parse(first);
                if (json.RootElement.String("type") != "session_meta") throw new InvalidDataException("历史片段缺少首行元数据。");
                var history = json.RootElement.Field("payload").Field("history_base");
                if (history.ValueKind == JsonValueKind.Object)
                {
                    var id = history.String("thread_id");
                    if (!Guid.TryParse(id, out _) || !history.Field("end_byte_offset").TryGetInt64(out var length) || length <= 0 || length > SnapshotFiles.MaximumBytes)
                        throw new InvalidDataException("暂不支持此历史引用格式。");
                    var candidates = new List<string>();
                    foreach (var store in new[] { "sessions", "archived_sessions" })
                    {
                        var folder = Path.Combine(root, store);
                        if (!Directory.Exists(folder)) continue;
                        var notices = new List<ReadNotice>();
                        candidates.AddRange(EnumerateFiles(root, folder, notices, token)
                            .Where(p => Path.GetFileName(PlainPath(p)).EndsWith(id + ".jsonl", StringComparison.OrdinalIgnoreCase))
                            .Select(p => ResolveRepresentation(root, p)));
                    }
                    var parents = candidates.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    if (parents.Length != 1) throw new InvalidDataException("找不到唯一的历史父片段：" + id);
                    Visit(parents[0], length);
                }
            }
            // A fork includes only its frozen prefix; never archive the parent's later messages.
            sources.Add(new($"history/{number}-" + (prefix.HasValue ? "prefix.jsonl" : Path.GetFileName(snapshot)), prefix.HasValue ? decoded : snapshot));
            segments.Add(decoded);
        }
    }
}
