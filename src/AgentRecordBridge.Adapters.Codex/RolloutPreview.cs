using System.Text.Json;
using AgentRecordBridge.AdapterSupport;
using AgentRecordBridge.Domain.Records;

namespace AgentRecordBridge.Adapters.Codex;

internal sealed class RolloutPreview
{
    private readonly int MaxCandidates;
    private readonly int MaxEntries;
    private readonly int MaxEntryCharacters;
    private readonly int MaxTextCharacters;
    private readonly List<Candidate> _entries = [];
    private readonly FileReferences _files;
    private readonly Dictionary<string, int> _snapshots = new(StringComparer.Ordinal);
    private string _cwd;
    private string _turn = "unscoped";
    private int _characters;
    private int _invalid;
    private int _unsupported;
    private bool _limited;
    private bool _paginated;
    private bool _hasHistoryBase;

    private RolloutPreview(string cwd, bool full)
    {
        _cwd = cwd;
        MaxCandidates = full ? 100_000 : 12_000;
        MaxEntries = full ? 100_000 : 2000;
        MaxEntryCharacters = full ? 16_000_000 : 20_000;
        MaxTextCharacters = full ? 64_000_000 : 4_000_000;
        _files = new(full ? 10_000 : 1000);
    }

    public static RecordPreview Read(string path, string expectedId, string cwd, CancellationToken token, bool full = false)
    {
        using var input = new JsonlFile(path, full ? SnapshotFiles.MaximumBytes : JsonlFile.MaxSnapshotBytes, token, full ? 32_000_000 : JsonlFile.MaxLineCharacters);
        var projection = new RolloutPreview(cwd, full);
        var identityChecked = false;
        foreach (var line in input.Lines(token))
        {
            token.ThrowIfCancellationRequested();
            if (projection._entries.Count >= projection.MaxCandidates || projection._characters >= projection.MaxTextCharacters)
            { projection._limited = true; break; }
            if (line.Oversized) { projection._invalid++; projection._limited = true; continue; }
            if (string.IsNullOrWhiteSpace(line.Text)) continue;
            try
            {
                using var document = JsonDocument.Parse(line.Text);
                var row = document.RootElement;
                if (row.String("type") == "session_meta")
                {
                    if (row.Field("payload").String("id") != expectedId)
                        throw new IOException("会话身份已变化，请重新刷新。");
                    identityChecked = true;
                }
                projection.Accept(row, line.Number);
            }
            catch (JsonException) { projection._invalid++; }
        }
        if (!identityChecked) throw new InvalidDataException("读取时未找到会话身份信息，请刷新后重试。");
        var notices = new List<ReadNotice>();
        if (projection._hasHistoryBase) notices.Add(new("history_base_not_expanded",
            "此会话引用了更早的历史片段；当前仅预览选中片段，之前的内容尚未拼接，不能视为完整聊天记录。"));
        if (input.DecodeFailed) notices.Add(new("compressed_read_error", "压缩记录不完整、已损坏或超出解码限制；仅展示已成功读取的部分。"));
        if (projection._invalid > 0) notices.Add(new("invalid_lines", $"有 {projection._invalid} 行未完成、过大或无法解析，已跳过；可稍后刷新。"));
        if (input.IsLimited || projection._limited) notices.Add(new("preview_limit", "此记录超过预览上限，部分内容未展示；原始记录未被修改。"));
        if (input.HasChanged) notices.Add(new("source_changed", "Codex 在读取期间更新了记录，本次只展示打开文件时的内容，请刷新查看后续消息。"));
        if (projection._unsupported > 0) notices.Add(new("unsupported_items", $"有 {projection._unsupported} 条当前不支持的事件未展示。"));
        if (projection._files.IsLimited) notices.Add(new("file_reference_limit", "部分文件引用超过识别上限，未全部列出。"));

        // Newer completed items are the UI projection; response items are a legacy fallback.
        // Choose per turn/category so an older prefix is retained in mixed-version histories.
        var priorities = projection._entries.GroupBy(entry => (entry.Turn, entry.Entry.Kind))
            .ToDictionary(group => group.Key, group => group.Max(entry => entry.Priority));
        var selected = projection._entries.Where(entry => entry.Priority == priorities[(entry.Turn, entry.Entry.Kind)])
            .OrderBy(entry => entry.Entry.SourceLine).ToArray();
        if (selected.Length > projection.MaxEntries) notices.Add(new("entry_limit", $"记录超过 {projection.MaxEntries} 条上限。"));
        if (!full) notices.Add(new("preview_only", "这是消息与文件引用预览，不是完整归档。文件存在仅代表当前磁盘内容可见，不代表历史版本已保存。"));
        return new(selected.Take(projection.MaxEntries).Select(entry => entry.Entry).ToArray(), projection._files.Files,
            notices.AsReadOnly(), input.OriginalLength,
            input.IsLimited || input.DecodeFailed || projection._hasHistoryBase || projection._limited || projection._invalid > 0 || projection._unsupported > 0 || selected.Length > projection.MaxEntries || projection._files.IsLimited);
    }

    private void Accept(JsonElement row, int line)
    {
        var type = row.String("type");
        var payload = row.Field("payload");
        var time = row.Time("timestamp");
        switch (type)
        {
            case "session_meta":
                _paginated = payload.String("history_mode") == "paginated";
                _hasHistoryBase |= payload.Field("history_base").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);
                if (payload.String("cwd").Length > 0) _cwd = payload.String("cwd");
                return;
            case "turn_context":
                if (payload.String("turn_id").Length > 0) _turn = payload.String("turn_id");
                if (payload.String("cwd").Length > 0) _cwd = payload.String("cwd");
                return;
            case "response_item": if (!_paginated) Response(payload, time, line); return;
            case "event_msg": Event(payload, time, line); return;
            case "compacted":
                if (_paginated) return;
                Add(RecordEntryKind.Compaction, "上下文压缩", "Codex 记录了上下文压缩。此处不将摘要替换为原始消息。", "", time, line, 1);
                return;
            case "token_usage_record": case "world_state": case "retained_context": case "dynamic_tools_updated":
                return;
            default: _unsupported++; return;
        }
    }

    private void Response(JsonElement item, DateTimeOffset? time, int line)
    {
        var type = item.String("type");
        if (type == "message")
        {
            var role = item.String("role");
            if (role is "user" or "assistant")
                Message(item, role == "user" ? RecordEntryKind.User : RecordEntryKind.Assistant, time, line, 1);
        }
        else if (type is "function_call" or "custom_tool_call")
            Add(RecordEntryKind.Tool, item.String("name"), item.String("arguments") is { Length: > 0 } arguments ? arguments : item.String("input"),
                item.String("id"), time, line, 1);
        else if (type is "function_call_output" or "custom_tool_call_output")
            Add(RecordEntryKind.Tool, "工具结果", Display(item.Field("output")), item.String("id"), time, line, 1);
        else if (type == "reasoning")
            Reasoning(item.Field("summary").Items().Where(part => part.String("type") == "summary_text")
                .Select(part => part.String("text")), item.String("id"), time, line, 1);
        else if (type != "additional_tools") _unsupported++;
    }

    private void Event(JsonElement payload, DateTimeOffset? time, int line)
    {
        var type = payload.String("type");
        if (type is "task_started" or "turn_started")
        {
            if (payload.String("turn_id").Length > 0) _turn = payload.String("turn_id");
            return;
        }
        if (type == "item_completed")
        {
            if (payload.String("turn_id").Length > 0) _turn = payload.String("turn_id");
            var item = payload.Field("item");
            var itemType = item.String("type").Replace("_", "", StringComparison.Ordinal).ToLowerInvariant();
            switch (itemType)
            {
                case "usermessage": Message(item, RecordEntryKind.User, time, line, 2); break;
                case "agentmessage": Message(item, RecordEntryKind.Assistant, time, line, 2); break;
                case "commandexecution":
                    Add(RecordEntryKind.Tool, "执行命令", $"{item.String("command")}\n\n{item.String("aggregated_output")}", item.String("id"), time, line, 2);
                    break;
                case "filechange":
                    Changes(item.Field("changes"), line);
                    Add(RecordEntryKind.Tool, "文件变更", Display(item.Field("changes")), item.String("id"), time, line, 2);
                    break;
                case "mcptoolcall": case "dynamictoolcall":
                    if (itemType == "dynamictoolcall" && ImportedToolHistory.TryRead(item, out var label, out var body))
                        Add(RecordEntryKind.Tool, label, body, item.String("id"), time, line, 2);
                    else
                        Add(RecordEntryKind.Tool, item.String("tool") is { Length: > 0 } name ? name : "工具调用",
                            $"{Display(item.Field("arguments"))}\n\n{Display(item.Field(itemType == "dynamictoolcall" ? "content_items" : "result"))}", item.String("id"), time, line, 2);
                    break;
                case "contextcompaction":
                    Add(RecordEntryKind.Compaction, "上下文压缩", "Codex 记录了上下文压缩。", item.String("id"), time, line, 2);
                    break;
                case "reasoning":
                    Reasoning(item.Field("summary_text").Items().Where(part => part.ValueKind == JsonValueKind.String)
                        .Select(part => part.GetString()!), item.String("id"), time, line, 2);
                    break;
                default: _unsupported++; break;
            }
        }
        else if (type is "user_message" or "agent_message")
        {
            var kind = type == "user_message" ? RecordEntryKind.User : RecordEntryKind.Assistant;
            Add(kind, kind == RecordEntryKind.User ? "你" : "Codex", payload.String("message"), "", time, line, 0);
            foreach (var image in payload.Field("local_images").Items())
                if (image.ValueKind == JsonValueKind.String) _files.Add(image.GetString()!, FileReferenceKind.Attachment, _cwd, line);
        }
        else if (type == "agent_reasoning" && !_paginated && !string.IsNullOrWhiteSpace(payload.String("text")))
            Reasoning([payload.String("text")], "", time, line, 0);
        // Status, accounting, delta and raw reasoning events are not displayed.
    }

    private void Reasoning(IEnumerable<string> summaries, string id, DateTimeOffset? time, int line, int priority)
    {
        // Only the producer's display summaries are projected. Raw/encrypted content
        // is never used as a fallback for a missing summary.
        var text = new System.Text.StringBuilder();
        foreach (var summary in summaries.Where(summary => !string.IsNullOrWhiteSpace(summary)))
        {
            if (text.Length > 0) text.Append('\n');
            var remaining = MaxEntryCharacters - text.Length;
            if (summary.Length > remaining)
            {
                text.Append(summary.AsSpan(0, Math.Max(0, remaining)));
                text.Append("\n[内容较长，预览已截断]");
                _limited = true;
                break;
            }
            text.Append(summary);
        }
        Add(RecordEntryKind.Reasoning, "思考", text.Length > 0 ? text.ToString() : "此记录未保存可显示的思考摘要。", id, time, line, priority);
    }

    private void Message(JsonElement item, RecordEntryKind kind, DateTimeOffset? time, int line, int priority)
    {
        var parts = new List<string>();
        var characters = 0;
        var content = item.Field("content");
        if (content.ValueKind == JsonValueKind.String) parts.Add(content.GetString()!);
        foreach (var part in content.Items())
        {
            var text = part.String("text");
            if (text.Length > 0 && characters < MaxEntryCharacters)
            {
                var available = MaxEntryCharacters - characters;
                parts.Add(text.Length > available ? text[..available] : text);
                characters += text.Length;
                if (text.Length > available) _limited = true;
            }
            var type = part.String("type").Replace("_", "", StringComparison.Ordinal).ToLowerInvariant();
            if (type is "inputimage" or "image" or "localimage" or "inputfile")
            {
                var path = part.String("path");
                if (path.Length == 0) path = part.String("image_url");
                if (path.Length == 0) path = part.String("url");
                if (path.Length == 0) path = part.String("file_url");
                if (path.Length == 0 && part.String("file_id").Length > 0) path = "codex-file:" + part.String("file_id");
                _files.Add(path, FileReferenceKind.Attachment, _cwd, line);
                parts.Add("[图片或附件，见“文件引用”]");
            }
        }
        var joined = string.Join("\n", parts);
        _files.FromText(joined, _cwd, line);
        Add(kind, kind == RecordEntryKind.User ? "你" : "Codex", joined, item.String("id"), time, line, priority);
    }

    private void Changes(JsonElement changes, int line)
    {
        if (changes.ValueKind == JsonValueKind.Object)
            foreach (var change in changes.EnumerateObject()) _files.Add(change.Name, FileReferenceKind.ChangedFile, _cwd, line);
        else foreach (var change in changes.Items()) _files.Add(change.String("path"), FileReferenceKind.ChangedFile, _cwd, line);
    }

    private void Add(RecordEntryKind kind, string label, string text, string id, DateTimeOffset? time, int line, int priority)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (text.Length > MaxEntryCharacters) { text = text[..MaxEntryCharacters] + "\n[内容较长，预览已截断]"; _limited = true; }
        var entry = new RecordEntry(id.Length == 0 ? $"line:{line}" : id, kind, time,
            string.IsNullOrWhiteSpace(label) ? "工具调用" : label, text, line);
        var candidate = new Candidate(_turn, entry, priority);
        var key = $"{_turn}:{kind}:{priority}:{id}";
        if (id.Length > 0 && _snapshots.TryGetValue(key, out var index))
        {
            _characters -= _entries[index].Entry.Text.Length;
            candidate = candidate with { Entry = entry with { SourceLine = _entries[index].Entry.SourceLine } };
            _entries[index] = candidate;
        }
        else
        {
            if (id.Length > 0) _snapshots[key] = _entries.Count;
            _entries.Add(candidate);
        }
        _characters += text.Length;
    }

    private static string Display(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null => "",
        JsonValueKind.String => value.GetString() ?? "",
        _ => value.GetRawText(),
    };

    private sealed record Candidate(string Turn, RecordEntry Entry, int Priority);
}
