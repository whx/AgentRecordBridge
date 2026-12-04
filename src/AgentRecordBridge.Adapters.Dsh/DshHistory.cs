using System.Text.Json;
using AgentRecordBridge.AdapterSupport;
using AgentRecordBridge.Domain.Records;

namespace AgentRecordBridge.Adapters.Dsh;

internal sealed record DshLog(string Id, int Version, string Title, string Workspace, DateTimeOffset? Created, bool Child, RecordPreview Preview);

internal static class DshHistory
{
    internal static bool IsEmptyReasoning(RecordEntryKind kind, string text) =>
        kind == RecordEntryKind.Reasoning && string.IsNullOrWhiteSpace(text);
    private static readonly HashSet<string> Controls = new(("agent-preset/selected approval/asked approval/decided approval/policy " +
        "compaction/start compaction/end compaction/prune feedback/message-delete feedback/message-put feedback/record " +
        "goal/change image/offload job/registered job/settled llm/retry llm/retry-started model/selection permission/preset plan/mode " +
        "request/context request/header sandbox/mode schedule/change session-log-deepseek/delivery-accepted session/end-seed " +
        "session/title session/title-llm-request step/start step/end subagent/catalog subagent/descriptor subagent/model-selection-policy " +
        "team/member team/mode team/task turn/start turn/end web/deepseek-search-llm-request").Split(' '));
    private static readonly HashSet<string> HistoryEvents = new(("agent/inbox/spliced command/run command/done deliverables/presented " +
        "hook/invoked hook/result team/message/delivered team/message/queued todo/write tool-workflow/agent-end tool-workflow/agent-start " +
        "tool-workflow/run-end tool-workflow/run-start tool/ptc-dispatch tool/ptc-dispatch-start workspace/changes").Split(' '));

    public static DshLog Read(string path, CancellationToken token, bool full = false, bool headerOnly = false, string? home = null)
    {
        SnapshotFiles.AssertLocalFile(path);
        using var input = new JsonlFile(path, full ? SnapshotFiles.MaximumBytes : JsonlFile.MaxSnapshotBytes, token, full ? 32_000_000 : JsonlFile.MaxLineCharacters);
        var notices = new List<ReadNotice>(); var rows = new List<(JsonElement Value, int Line)>(); JsonElement header = default;
        var partial = false; var sequence = 0L; var title = "";
        foreach (var line in input.Lines(token))
        {
            if (string.IsNullOrWhiteSpace(line.Text) && !line.Oversized) continue;
            try
            {
                if (line.Oversized) throw new InvalidDataException("日志行超过读取上限。");
                using var json = JsonDocument.Parse(line.Text!); var row = json.RootElement;
                if (header.ValueKind == JsonValueKind.Undefined)
                {
                    if (row.String("type") != "session" || row.String("id").Length == 0 || !row.Field("version").TryGetInt32(out var v) || v is < 0 or > 4)
                        throw new InvalidDataException("尚不支持该 dsh 会话格式。");
                    if (v != DshStore.Generation(path)) throw new InvalidDataException("dsh 文件名称与格式版本不一致。");
                    header = row.Clone(); continue;
                }
                var packed = row.String("type") is "text-chunks" or "reasoning-chunks" or "tool-call-chunks";
                if (!row.Field(packed ? "seq0" : "seq").TryGetInt64(out var seq) || seq != sequence)
                    throw new InvalidDataException("dsh 事件序号不连续。");
                var count = packed ? row.Field("data").Field(row.String("type") == "tool-call-chunks" ? "args" : "texts").GetArrayLength() : 1;
                if (count < 1 || sequence + count > 100000) throw new InvalidDataException("dsh 事件数量超过 100000 条上限。");
                sequence += count;
                if (row.String("type") == "session/title") title = row.Field("data").String("title");
                if (!headerOnly) rows.Add((row.Clone(), line.Number));
            }
            catch (Exception ex) when (DshStore.IsReadError(ex))
            {
                if (full || header.ValueKind == JsonValueKind.Undefined) throw new InvalidDataException("dsh 日志不完整或格式不兼容：" + ex.Message, ex);
                partial = true; notices.Add(new("invalid_lines", "日志尚未写完或格式不完整，预览到此为止。")); break;
            }
        }
        if (header.ValueKind == JsonValueKind.Undefined) throw new InvalidDataException("缺少 dsh 会话头。");
        if (input.IsLimited || input.DecodeFailed || input.HasChanged)
        {
            if (full) throw new InvalidDataException("dsh 日志不完整、超过上限或读取期间发生变化，未导出部分记录。");
            partial = true; notices.Add(new("preview_limit", "预览达到读取边界；完整导出会重新读取并检查。"));
        }
        var entries = new List<RecordEntry>(); var files = new FileReferences(full ? 50000 : 1000);
        var workspace = header.String("cwd"); var currentWorkspace = workspace;
        var tools = new Dictionary<string, (int Slot, string Name, string Arguments)>();
        var settled = rows.Where(r => r.Value.String("type") == "assistant/message")
            .Select(r => Coordinate(r.Value.Field("data"))).ToHashSet();
        var chunks = new Dictionary<string, (RecordEntryKind Kind, string Text, int Line, DateTimeOffset? Time)>();
        foreach (var (row, line) in rows)
        {
            token.ThrowIfCancellationRequested(); var type = row.String("type"); var data = row.Field("data"); var time = row.Time("time");
            if (type == "user/message")
            {
                if (row.Field("surfaceOp").ValueKind == JsonValueKind.Object) continue; // Model-only replacement; original transcript remains visible.
                var source = data.Field("source").String("kind");
                Blocks(data.Field("content"), source.Length == 0 || source == "user" ? RecordEntryKind.User : RecordEntryKind.Compaction,
                    source.Length == 0 || source == "user" ? "用户" : "上下文 · " + source, line, time);
            }
            else if (type == "assistant/message")
            { if (row.Field("surfaceOp").ValueKind != JsonValueKind.Object) Blocks(data.Field("message").Field("content"), RecordEntryKind.Assistant, "助手", line, time); }
            else if (type == "tool/call") Tool(data.String("callId"), data.String("name"), Raw(data.Field("arguments")), line, time);
            else if (type == "tool/result")
            {
                if (row.Field("surfaceOp").ValueKind == JsonValueKind.Object) continue;
                var message = data.Field("message"); var id = message.String("toolCallId");
                var marker = data.Field("meta").Field("agentrecordbridge");
                var result = ContentText(message.Field("content"));
                var hasCall = tools.TryGetValue(id, out var call);
                var marked = marker.Field("version").ValueKind == JsonValueKind.Number && marker.Field("version").GetInt32() == 1 &&
                    hasCall && call.Name == "agentrecordbridge_history";
                var kind = marked && marker.String("kind") == "Compaction" ? RecordEntryKind.Compaction : RecordEntryKind.Tool;
                var label = marked ? marker.String("label") : hasCall ? call.Name : "工具结果";
                var body = marked ? result : (hasCall ? call.Arguments + "\n\n" : "") + result +
                    (message.Field("isError").ValueKind == JsonValueKind.True ? "\n[工具报告错误]" : "");
                if (hasCall) entries[call.Slot] = entries[call.Slot] with { Kind = kind, Label = label, Text = body };
                else Add(kind, label, body, line, time);
                tools.Remove(id);
                files.FromText(body, currentWorkspace, line);
                References(message.Field("content"), line); References(data.Field("meta"), line);
            }
            else if (type is "system/message" or "developer/message")
            { /* Configuration is kept in the raw archive, not injected as a user's conversation. */ }
            else if (type == "compaction/summary") Blocks(data.Field("summary"), RecordEntryKind.Compaction, "上下文摘要", line, time);
            else if (type == "working-directory/change")
            { if (data.String("cwd") is { Length: > 0 } cwd) currentWorkspace = cwd; }
            else if (type is "assistant/chunk" or "text-chunks" or "reasoning-chunks" or "tool-call-chunks")
            {
                if (settled.Contains(Coordinate(data))) continue;
                if (type.EndsWith("-chunks", StringComparison.Ordinal))
                {
                    var block = type == "reasoning-chunks" ? RecordEntryKind.Reasoning : type == "text-chunks" ? RecordEntryKind.Assistant : RecordEntryKind.Tool;
                    Chunk(Coordinate(data) + ":" + data.Field("index"), block,
                        string.Concat(data.Field(type == "tool-call-chunks" ? "args" : "texts").Items().Select(v => v.GetString())), line, row.Time("time0"));
                }
                else
                {
                    var chunk = data.Field("chunk"); var chunkType = chunk.String("type");
                    if (chunkType is "text-delta" or "reasoning-delta" or "tool-call-delta")
                        Chunk(Coordinate(data) + ":" + chunk.Field("index"), chunkType == "reasoning-delta" ? RecordEntryKind.Reasoning :
                            chunkType == "text-delta" ? RecordEntryKind.Assistant : RecordEntryKind.Tool,
                            chunkType == "tool-call-delta" ? chunk.String("argumentsDelta") : chunk.String("text"), line, time);
                }
            }
            else if (type == "assistant/attempt")
            {
                // Only visible stream blocks are projected. Provider replay state stays in the raw archive.
                var attempt = new Dictionary<string, (RecordEntryKind Kind, string Text)>();
                foreach (var item in data.Field("stream").Items())
                {
                    var chunk = item.String("type") == "chunk" ? item.Field("chunk") : item;
                    var chunkType = chunk.String("type"); var index = chunk.Field("index").ToString();
                    if (chunkType == "block-end")
                    {
                        var block = chunk.Field("block");
                        if (block.String("type") is "reasoning" or "text")
                            attempt[index] = (block.String("type") == "reasoning" ? RecordEntryKind.Reasoning : RecordEntryKind.Tool, block.String("text"));
                    }
                    else if (chunkType is "text-delta" or "reasoning-delta" or "text-chunks" or "reasoning-chunks")
                    {
                        var text = chunkType.EndsWith("-chunks", StringComparison.Ordinal) ? string.Concat(chunk.Field("texts").Items().Select(v => v.GetString())) : chunk.String("text");
                        attempt[index] = (chunkType.StartsWith("reasoning", StringComparison.Ordinal) ? RecordEntryKind.Reasoning : RecordEntryKind.Tool,
                            (attempt.TryGetValue(index, out var prior) ? prior.Text : "") + text);
                    }
                }
                foreach (var block in attempt.Values) Add(block.Kind, block.Kind == RecordEntryKind.Reasoning ? "思考摘要" : "未提交的模型尝试", block.Text, line, time);
            }
            else if (Controls.Contains(type)) continue;
            else if (HistoryEvents.Contains(type) || row.Field("ignorable").ValueKind == JsonValueKind.True)
            { Add(RecordEntryKind.Tool, type, Raw(data), line, time); References(data, line); }
            else
            {
                if (full) throw new InvalidDataException("dsh 存在未支持的必需事件：" + type + "，未导出可能不完整的记录。");
                partial = true; Add(RecordEntryKind.Tool, type, Raw(data), line, time);
                if (notices.Count < 50) notices.Add(new("unsupported_event", "此会话包含未支持的必需事件：" + type));
            }
        }
        foreach (var chunk in chunks.Values) Add(chunk.Kind, chunk.Kind == RecordEntryKind.Reasoning ? "思考摘要" : "未完成输出", chunk.Text, chunk.Line, chunk.Time);
        if (files.IsLimited) { if (full) throw new InvalidDataException("文件引用超过完整导出上限。"); partial = true; notices.Add(new("file_reference_limit", "文件引用达到预览上限。")); }
        var ordered = entries.OrderBy(e => e.SourceLine).ToArray();
        if (!full && ordered.Length > 2000) { ordered = ordered.Take(2000).ToArray(); partial = true; }
        if (!full) ordered = ordered.Select(e => { if (e.Text.Length <= 20000) return e; partial = true; return e with { Text = e.Text[..20000] + "\n…（预览已截断）" }; }).ToArray();
        if (partial && !notices.Any(n => n.Code == "preview_limit")) notices.Add(new("preview_limit", "部分内容仅在完整导出中读取。"));
        return new(header.String("id"), header.Field("version").GetInt32(), title.Length > 0 ? title : "会话 " + header.String("id"), workspace,
            header.Time("createdAt"), header.String("origin") == "subagent" || header.Field("delegationDepth").ValueKind == JsonValueKind.Number && header.Field("delegationDepth").GetInt32() > 0,
            new(ordered, files.Files, notices, input.OriginalLength, partial));

        void Add(RecordEntryKind kind, string label, string text, int line, DateTimeOffset? time)
        {
            // dsh can settle an empty reasoning block before its answer; it has no display history.
            if (IsEmptyReasoning(kind, text)) return;
            entries.Add(new("dsh-" + entries.Count, kind, time, label, text, line));
            files.FromText(text, currentWorkspace, line);
        }
        void Tool(string id, string name, string arguments, int line, DateTimeOffset? time)
        {
            if (id.Length == 0) throw new InvalidDataException("dsh 工具记录缺少 ID。");
            if (!tools.ContainsKey(id)) { tools[id] = (entries.Count, name, arguments); Add(RecordEntryKind.Tool, name, arguments, line, time); }
            try { using var args = JsonDocument.Parse(arguments); References(args.RootElement, line); } catch (JsonException) { }
        }
        void Chunk(string key, RecordEntryKind kind, string text, int line, DateTimeOffset? time)
        { chunks[key] = chunks.TryGetValue(key, out var old) ? old with { Text = old.Text + text } : (kind, text, line, time); }
        void Blocks(JsonElement content, RecordEntryKind kind, string label, int line, DateTimeOffset? time)
        {
            if (content.ValueKind == JsonValueKind.String) { Add(kind, label, content.GetString()!, line, time); return; }
            foreach (var block in content.Items())
            {
                switch (block.String("type"))
                {
                    case "text": Add(kind, label, block.String("text"), line, time); break;
                    case "reasoning": Add(RecordEntryKind.Reasoning, "思考摘要", block.String("text"), line, time); break;
                    case "tool-call": Tool(block.String("id"), block.String("name"), block.String("arguments"), line, time); break;
                    case "image": case "file":
                        References(block, line);
                        break;
                    default:
                        if (full) throw new InvalidDataException("dsh 包含未识别的消息块：" + block.String("type"));
                        partial = true; break;
                }
            }
        }
        void References(JsonElement value, int line)
        {
            if (value.ValueKind == JsonValueKind.Array) { foreach (var child in value.EnumerateArray()) References(child, line); return; }
            if (value.ValueKind != JsonValueKind.Object) return;
            var attachment = value.Field("attachment"); var id = attachment.String("attachmentId");
            if (home is not null && id.StartsWith("sha256:", StringComparison.Ordinal) && id.Length == 71 && id[7..].All(char.IsAsciiHexDigit))
            {
                var hash = id[7..]; var name = attachment.String("name");
                var path = Path.Combine(home, "attachments", "v1", "objects", hash[..2], hash);
                if (value.String("type") == "file")
                {
                    if (name.Length == 0 || name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..") throw new IOException("dsh 附件文件名不安全。");
                    path = Path.Combine(home, "attachments", "v1", "files", hash[..2], hash, name);
                }
                files.Add(path, FileReferenceKind.Attachment, "", line);
            }
            foreach (var property in value.EnumerateObject())
            {
                if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) References(property.Value, line);
                else if (property.Value.ValueKind == JsonValueKind.String && property.Name is "path" or "filePath" or "file_path" or "absolutePath" or "url" or "image_url")
                    files.Add(property.Value.GetString()!, property.Name.Contains("url") ? FileReferenceKind.Attachment : FileReferenceKind.ChangedFile, currentWorkspace, line);
            }
        }
    }
    private static string Coordinate(JsonElement data) => data.Field("turn") + ":" + data.Field("step");
    private static string Raw(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()! : value.ValueKind == JsonValueKind.Undefined ? "" : value.GetRawText();
    private static string ContentText(JsonElement content) => content.ValueKind == JsonValueKind.String ? content.GetString()! :
        string.Join("\n", content.Items().Select(b => b.String("type") == "text" ? b.String("text") : Raw(b)));
}
