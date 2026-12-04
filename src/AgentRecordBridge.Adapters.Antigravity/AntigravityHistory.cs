using System.Text.Json;
using AgentRecordBridge.AdapterSupport;
using AgentRecordBridge.Domain.Records;

namespace AgentRecordBridge.Adapters.Antigravity;

internal static class AntigravityHistory
{
    internal const string ArchiveTool = "agentrecordbridge_history";
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    public static RecordPreview Project(AntigravityNativeHistory history, string workspace, string? extraction, long bytes, bool full, CancellationToken cancellationToken = default)
    {
        var entries = new List<RecordEntry>();
        var notices = new List<ReadNotice>();
        var references = new FileReferences(full ? 10000 : 1000);
        var embedded = new List<FileReference>();
        var partial = false;
        long textBytes = 0, assetBytes = 0;
        if (history.HasParentReferences)
        {
            if (full) throw new InvalidDataException("此 Antigravity 记录包含尚未展开的父会话引用，不能导出不完整历史。");
            partial = true;
            notices.Add(new("history_base_not_expanded", "此记录还引用父会话；当前仅预览本条正文，完整导出暂不可用。"));
        }
        for (var i = 0; i < history.Steps.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var step = history.Steps[i];
            var line = i + 1;
            var metadata = step.Object("metadata");
            var time = DateTimeOffset.TryParse(metadata.Text("createdAt"), out var parsed) ? parsed : (DateTimeOffset?)null;
            var type = step.Text("type");
            if (type == "CORTEX_STEP_TYPE_USER_INPUT")
            {
                var input = step.Object("userInput");
                var items = input.Array("items").Select(item => item.Text("text")).Where(text => text.Length > 0).ToArray();
                var text = items.Length > 0 ? string.Join("\n", items) : input.Text("query");
                if (text.Length == 0) text = input.Text("userResponse");
                Add(RecordEntryKind.User, "用户", text);
                References(input, FileReferenceKind.Attachment, 0);
                foreach (var media in input.Array("media")) Attachment(media, "inlineData", media.Text("mimeType"));
                foreach (var image in input.Array("images")) Attachment(image, "base64Data", image.Text("mimeType"));
            }
            else if (type == "CORTEX_STEP_TYPE_PLANNER_RESPONSE")
            {
                var planner = step.Object("plannerResponse");
                // Only the native display summary is portable reasoning. Never expose rawThinking or provider signatures.
                Add(RecordEntryKind.Reasoning, "思考摘要", planner.Text("thinking"));
                Add(RecordEntryKind.Assistant, "助手", planner.Text("modifiedResponse") is { Length: > 0 } modified ? modified : planner.Text("response"));
                foreach (var media in planner.Array("media")) Attachment(media, "inlineData", media.Text("mimeType"));
                foreach (var media in planner.Array("media")) References(media, FileReferenceKind.Attachment, 0);
            }
            else if (type == "CORTEX_STEP_TYPE_NOTIFY_USER")
            {
                var payload = step.Object("notifyUser");
                Add(RecordEntryKind.Assistant, "助手", payload.Text("notificationContent"));
                References(payload, FileReferenceKind.ChangedFile, 0);
            }
            else if (type == "CORTEX_STEP_TYPE_FINISH" && step.Object("finish").Text("outputString") is { Length: > 0 } finish)
                Add(RecordEntryKind.Assistant, "助手", finish);
            else
            {
                var call = metadata.Object("toolCall");
                var generic = step.Object("generic");
                var result = generic.Object("result");
                var render = result.Object("stepRenderInfo");
                var saved = result.Object("metadata");
                foreach (var media in result.Array("media")) Attachment(media, "inlineData", media.Text("mimeType"));
                if (call.Text("name") == ArchiveTool && saved.Text("arb_format") == "1")
                {
                    var kind = saved.Text("arb_kind") == "Compaction" ? RecordEntryKind.Compaction : RecordEntryKind.Tool;
                    Add(kind, saved.Text("arb_label"), result.Text("result"), allowEmpty: true);
                }
                else
                {
                    var label = render.Text("title");
                    if (label.Length == 0) label = metadata.Text("toolSummary");
                    if (label.Length == 0) label = call.Text("name");
                    if (label.Length == 0) label = type.Replace("CORTEX_STEP_TYPE_", "", StringComparison.Ordinal);
                    var parts = new List<string>();
                    if (call.Text("name").Length > 0) parts.Add("工具：" + call.Text("name"));
                    if (call.Text("argumentsJson").Length > 0) parts.Add("参数：\n" + call.Text("argumentsJson"));
                    parts.Add("历史状态：" + step.Text("status"));
                    if (type == "CORTEX_STEP_TYPE_GENERIC")
                    {
                        if (call.Text("argumentsJson").Length == 0 && generic.Object("args").EnumerateObject().Any()) parts.Add("参数：\n" + Format(generic.Object("args")));
                        if (result.Text("result").Length > 0) parts.Add(result.Text("result"));
                        if (render.Text("markdown") is { Length: > 0 } markdown && !parts.Contains(markdown)) parts.Add(markdown);
                        foreach (var property in result.EnumerateObject().Where(p => p.Name is not ("result" or "stepRenderInfo" or "media")))
                            parts.Add(property.Name + ":\n" + Format(property.Value));
                        if (render.Array("contentBlocks").Any()) parts.Add("内容：\n" + JsonSerializer.Serialize(render.Array("contentBlocks"), Pretty));
                    }
                    else
                        foreach (var property in step.EnumerateObject().Where(p => p.Name is not ("type" or "status" or "metadata")))
                            parts.Add(property.Name + ":\n" + Format(property.Value));
                    Add(RecordEntryKind.Tool, label.Length > 0 ? label : "历史步骤", string.Join("\n\n", parts));
                }
                References(step, FileReferenceKind.ChangedFile, 0);
                if (call.Text("argumentsJson") is { Length: > 0 } arguments)
                    try { using var args = JsonDocument.Parse(arguments); References(args.RootElement, FileReferenceKind.ChangedFile, 0); }
                    catch (JsonException) { }
            }
            if (!full && entries.Count >= 2000) { partial = true; break; }

            void Add(RecordEntryKind kind, string label, string text, bool allowEmpty = false)
            {
                if (!allowEmpty && text.Length == 0) return;
                textBytes += System.Text.Encoding.UTF8.GetByteCount(text);
                if (full && (textBytes > SnapshotFiles.MaximumBytes || entries.Count >= 200000)) throw new InvalidDataException("Antigravity 完整历史超过导出上限。");
                references.FromText(text, workspace, line);
                if (!full && text.Length > 20000) { text = text[..20000] + "\n…（预览已截断，导出使用完整内容）"; partial = true; }
                entries.Add(new($"step-{line}-{entries.Count}", kind, time, label, text, line));
            }
            void References(JsonElement value, FileReferenceKind kind, int depth)
            {
                if (depth > 24) return;
                if (value.ValueKind == JsonValueKind.Array) { foreach (var child in value.EnumerateArray()) References(child, kind, depth + 1); return; }
                if (value.ValueKind != JsonValueKind.Object) return;
                foreach (var property in value.EnumerateObject())
                {
                    if (property.Name is "metadata" or "rawThinking" or "thinkingSignature" or "signature") continue;
                    if (property.Name is "uri" or "fileUri" or "absolutePathUri" or "fullOutputUri" or "path" or "filePath" or "TargetFile" or "TargetPath" or "FilePath" or "AbsolutePath" or "OutputPath" or "ArtifactPath")
                    { if (property.Value.ValueKind == JsonValueKind.String) references.Add(property.Value.GetString()!, kind, workspace, line); }
                    else if (property.Name is "reviewAbsoluteUris")
                    { foreach (var child in value.Array(property.Name)) if (child.ValueKind == JsonValueKind.String) references.Add(child.GetString()!, kind, workspace, line); }
                    else References(property.Value, kind, depth + 1);
                }
            }
            void Attachment(JsonElement value, string dataKey, string mime)
            {
                if (value.Text("uri") is { Length: > 0 } uri) references.Add(uri, FileReferenceKind.Attachment, workspace, line);
                if (value.Text(dataKey) is not { Length: > 0 } encoded) return;
                if (extraction is null) { embedded.Add(new("内嵌附件", null, FileReferenceKind.Attachment, FileAvailability.Embedded, line)); return; }
                if (encoded.Length > 90_000_000) throw new InvalidDataException("Antigravity 内嵌附件过大。");
                byte[] data;
                try { data = Convert.FromBase64String(encoded); }
                catch (FormatException) { throw new InvalidDataException("Antigravity 内嵌附件编码损坏。"); }
                assetBytes += data.Length;
                if (assetBytes > SnapshotFiles.MaximumBytes) throw new InvalidDataException("Antigravity 内嵌附件超过 256 MiB。");
                var extension = mime switch { "image/png" => ".png", "image/jpeg" => ".jpg", "image/webp" => ".webp", "application/pdf" => ".pdf", "text/plain" => ".txt", _ => ".bin" };
                var path = Path.Combine(extraction, $"embedded-{line}-{embedded.Count}{extension}");
                using (var file = new FileStream(path, FileMode.CreateNew)) file.Write(data);
                embedded.Add(new($"内嵌附件 {line}-{embedded.Count}{extension}", path, FileReferenceKind.Attachment, FileAvailability.Present, line));
            }
        }
        if (references.IsLimited)
        {
            if (full) throw new InvalidDataException("Antigravity 文件引用超过导出上限。");
            partial = true;
            notices.Add(new("file_reference_limit", "文件引用较多，预览已达到上限。"));
        }
        if (partial) notices.Add(new("preview_limit", "此处为有限预览；完整导出会重新读取完整历史。"));
        return new(entries, [.. references.Files, .. embedded], notices, bytes, partial);
    }

    private static string Format(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : JsonSerializer.Serialize(value, Pretty);
}
