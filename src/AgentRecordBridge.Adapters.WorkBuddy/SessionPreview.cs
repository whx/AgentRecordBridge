using System.Text;
using System.Text.Json;
using AgentRecordBridge.AdapterSupport;
using AgentRecordBridge.Domain.Records;

namespace AgentRecordBridge.Adapters.WorkBuddy;

internal sealed class SessionPreview(string cwd, bool full = false)
{
    private readonly int MaxText = full ? 16_000_000 : 20000;
    private readonly List<RecordEntry> _entries = [];
    private readonly Dictionary<string, int> _entryIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ToolRecord> _tools = new(StringComparer.Ordinal);
    private readonly FileReferences _files = new(full ? 10_000 : 1000);
    private string _cwd = cwd;
    private int _characters, _invalid, _unsupported;
    private bool _limited;
    private sealed record ToolRecord(string Id, string Name, string Input, string Output, int Line, DateTimeOffset? Time);

    public static RecordPreview Read(string root, string path, SessionHeader header, string? indexedCwd,
        List<ReadNotice> notices, CancellationToken token, bool full = false)
    {
        var projection = new SessionPreview(string.IsNullOrWhiteSpace(header.Cwd) ? indexedCwd ?? "" : header.Cwd, full);
        using var input = new JsonlFile(path, full ? SnapshotFiles.MaximumBytes : JsonlFile.MaxSnapshotBytes, token, full ? 32_000_000 : JsonlFile.MaxLineCharacters);
        var maxEntries = full ? 100_000 : 2000;
        var checkedIdentity = false;
        foreach (var line in input.Lines(token))
        {
            if (projection._entries.Count >= (full ? 100_000 : 12000) || projection._characters >= (full ? 64_000_000 : 4000000))
            { projection._limited = true; break; }
            if (line.Oversized) { projection._invalid++; projection._limited = true; continue; }
            if (string.IsNullOrWhiteSpace(line.Text)) continue;
            try
            {
                using var document = JsonDocument.Parse(line.Text);
                var row = document.RootElement;
                if (row.String("sessionId") is { Length: > 0 } id)
                {
                    if (id != header.Id) throw new IOException("会话身份已变化，请刷新后重试。");
                    checkedIdentity = true;
                }
                projection.Accept(row, line.Number);
            }
            catch (JsonException) { projection._invalid++; }
        }
        if (!checkedIdentity) throw new InvalidDataException("未找到 WorkBuddy 会话身份。");
        projection.ReadFileIndexes(root, header.Id, notices, token);
        if (projection._invalid > 0) notices.Add(new("invalid_lines", $"有 {projection._invalid} 行损坏、过大或尚未写完，已跳过。"));
        if (input.IsLimited || projection._limited || projection._entries.Count > maxEntries)
            notices.Add(new("preview_limit", "此会话超过预览上限，部分内容未展示；原始记录未修改。"));
        if (input.HasChanged) notices.Add(new("source_changed", "WorkBuddy 在读取期间更新了正文，可刷新查看后续消息。"));
        if (projection._unsupported > 0) notices.Add(new("unsupported_items", $"有 {projection._unsupported} 条暂不支持的事件或内容未展示。"));
        if (projection._files.IsLimited) notices.Add(new("file_reference_limit", "文件引用较多，部分引用未展示。"));
        if (!full) notices.Add(new("preview_only", "本页为只读预览。文件存在表示当前磁盘可见，尚未打包附件或保存历史文件版本。"));
        return new(projection._entries.OrderBy(entry => entry.SourceLine).Take(maxEntries).ToArray(), projection._files.Files,
            notices.AsReadOnly(), input.OriginalLength, projection._limited || input.IsLimited || projection._invalid > 0 ||
            projection._unsupported > 0 || projection._entries.Count > maxEntries || projection._files.IsLimited ||
            notices.Any(notice => notice.Code is "file_index_unreadable" or "file_index_unsupported"));
    }

    private void Accept(JsonElement row, int line)
    {
        if (row.String("cwd").Length > 0) _cwd = row.String("cwd");
        var time = row.Time("timestamp");
        var id = row.String("id");
        switch (row.String("type"))
        {
            case "session-meta":
                if (row.Field("meta").String("cwd").Length > 0) _cwd = row.Field("meta").String("cwd");
                break;
            case "message":
                var role = row.String("role");
                if (role is not ("user" or "assistant")) break;
                var text = Content(row.Field("content"), line, attachments: true, userMessage: role == "user");
                _files.FromText(text, _cwd, line);
                Add(id, role == "user" ? RecordEntryKind.User : RecordEntryKind.Assistant,
                    role == "user" ? "你" : "WorkBuddy", text, time, line);
                break;
            case "reasoning":
                // rawContent, providerData and signatures are never substituted for display content.
                var summary = Content(row.Field("content"), line, attachments: false);
                Add(id, RecordEntryKind.Reasoning, "思考", string.IsNullOrWhiteSpace(summary)
                    ? "此记录未保存可显示的思考摘要。" : summary, time, line);
                break;
            case "function_call": Tool(row, line, result: false); break;
            case "function_call_result": Tool(row, line, result: true); break;
            case "file-history-snapshot":
                var tracked = row.Field("snapshot").Field("trackedFileBackups");
                if (tracked.ValueKind == JsonValueKind.Object)
                    foreach (var file in tracked.EnumerateObject()) _files.Add(file.Name, FileReferenceKind.ChangedFile, _cwd, line);
                break;
            case "ai-title": case "custom-title": case "credit-usage": case "acp-terminal-state": break;
            default: _unsupported++; break;
        }
    }

    private string Content(JsonElement content, int line, bool attachments, bool userMessage = false)
    {
        var text = new StringBuilder();
        var blocks = content.ValueKind == JsonValueKind.Array ? content.Items() : [content];
        foreach (var block in blocks)
        {
            var value = "";
            if (block.ValueKind == JsonValueKind.String) value = block.GetString()!;
            else if (block.ValueKind == JsonValueKind.Object)
            {
                var type = block.String("type");
                if (type is "text" or "input_text" or "output_text") value = block.String("text");
                else if (attachments && type == "image_blob_ref")
                {
                    _files.Add(block.String("blob_path"), FileReferenceKind.Attachment, _cwd, line);
                    value = "[图片附件，见“文件引用”]";
                }
                else _unsupported++;
            }
            if (value.Length == 0) continue;
            if (userMessage) value = UserMessageEnvelope.Project(value);
            if (text.Length > 0) text.Append('\n');
            if (text.Length + value.Length > MaxText)
            {
                text.Append(value.AsSpan(0, Math.Max(0, MaxText - text.Length)));
                _limited = true;
                text.Append("\n[内容较长，预览已截断]");
                break;
            }
            text.Append(value);
        }
        return userMessage ? UserMessageEnvelope.Project(text.ToString()) : text.ToString();
    }

    private void Tool(JsonElement row, int line, bool result)
    {
        var callId = row.String("callId");
        if (callId.Length == 0) callId = row.String("id") is { Length: > 0 } id ? id : $"line:{line}";
        var previous = _tools.GetValueOrDefault(callId);
        var name = row.String("name");
        if (name.Length == 0) name = previous?.Name ?? "工具调用";
        var record = previous ?? new(callId, name, "", "", line, row.Time("timestamp"));
        if (ImportedToolHistory.TryReadLabel(row) is { } originalLabel)
        {
            // Our archive cards contain the complete original display text in their
            // result. Do not accumulate synthetic input metadata on subsequent exports.
            record = record with { Name = originalLabel, Input = "" };
            if (result)
            {
                var output = Content(row.Field("output"), line, attachments: true);
                _files.FromText(output, _cwd, line);
                record = record with { Output = output };
                Add(record.Id, RecordEntryKind.Tool, originalLabel, output, record.Time, record.Line);
            }
            _tools[callId] = record;
            return;
        }
        if (result)
        {
            var output = Content(row.Field("output"), line, attachments: true);
            _files.FromText(output, _cwd, line);
            record = record with { Name = name, Output = output };
        }
        else
        {
            var arguments = row.Field("arguments");
            JsonDocument? parsed = null;
            try
            {
                if (arguments.ValueKind == JsonValueKind.String)
                {
                    try { parsed = JsonDocument.Parse(arguments.GetString()!); arguments = parsed.RootElement; }
                    catch (JsonException) { }
                }
                var command = arguments.String("command");
                var input = command.Length > 0 ? command : arguments.ValueKind == JsonValueKind.String ? arguments.GetString()! :
                    arguments.ValueKind == JsonValueKind.Undefined ? "" : arguments.GetRawText();
                DiscoverToolFiles(name, arguments, line);
                record = record with { Name = name, Input = Clip(input) };
            }
            finally { parsed?.Dispose(); }
        }
        _tools[callId] = record;
        var label = name is "Bash" or "PowerShell" ? "执行命令" : name;
        var details = record.Input + (record.Output.Length > 0 ? "\n\n" + record.Output : "");
        if (string.IsNullOrWhiteSpace(details)) details = "工具记录未保存可显示的输入或结果。";
        Add(record.Id, RecordEntryKind.Tool, label, details, record.Time, record.Line);
    }

    private void DiscoverToolFiles(string name, JsonElement arguments, int line)
    {
        if (name is "Write" or "Edit") _files.Add(arguments.String("file_path"), FileReferenceKind.ChangedFile, _cwd, line);
        if (name == "Read") _files.Add(arguments.String("file_path"), FileReferenceKind.MessageLink, _cwd, line);
        if (name == "ViewImage") _files.Add(arguments.String("image_path"), FileReferenceKind.Attachment, _cwd, line);
        if (name == "present_files")
            foreach (var file in arguments.Field("files").Items())
                if (file.ValueKind == JsonValueKind.String)
                    _files.Add(file.GetString()!, FileReferenceKind.ChangedFile,
                        arguments.String("cwd").Length > 0 ? arguments.String("cwd") : _cwd, line);
    }

    private void Add(string id, RecordEntryKind kind, string label, string text, DateTimeOffset? time, int line)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        text = Clip(text);
        var key = $"{kind}:{(id.Length == 0 ? $"line:{line}" : id)}";
        var entry = new RecordEntry(key, kind, time, label, text, line);
        if (_entryIds.TryGetValue(key, out var index))
        {
            _characters -= _entries[index].Text.Length;
            _entries[index] = entry with { SourceLine = _entries[index].SourceLine };
        }
        else { _entryIds[key] = _entries.Count; _entries.Add(entry); }
        _characters += text.Length;
    }

    private string Clip(string text)
    {
        if (text.Length <= MaxText) return text;
        _limited = true;
        return text[..MaxText] + "\n[内容较长，预览已截断]";
    }

    private void ReadFileIndexes(string root, string id, List<ReadNotice> notices, CancellationToken token)
    {
        foreach (var folder in new[] { "artifact-index", "changes-index" })
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(root, folder, id + ".json");
            if (!File.Exists(path)) continue;
            try
            {
                StorePaths.RejectLinks(root, path);
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (file.Length > 8L * 1024 * 1024) throw new InvalidDataException("文件索引超过上限。");
                var bytes = new byte[(int)file.Length];
                file.ReadExactly(bytes);
                token.ThrowIfCancellationRequested();
                var offset = bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? 3 : 0;
                using var json = JsonDocument.Parse(bytes.AsMemory(offset));
                var data = json.RootElement;
                if (data.Field("version").ValueKind != JsonValueKind.Number || !data.Field("version").TryGetInt32(out var version) || version != (folder == "artifact-index" ? 1 : 2))
                { notices.Add(new("file_index_unsupported", "某个文件索引版本暂不支持，已保留正文预览。")); continue; }
                if (folder == "artifact-index")
                {
                    foreach (var artifact in data.Field("artifacts").Items())
                    {
                        token.ThrowIfCancellationRequested();
                        var owner = artifact.Field("_meta").String("ownerConversationId");
                        if (owner.Length > 0 && owner != id) continue;
                        _files.Add(artifact.String("uri"), FileReferenceKind.ChangedFile, _cwd, 0);
                    }
                }
                else foreach (var change in data.Field("changes").Items())
                {
                    token.ThrowIfCancellationRequested();
                    if (change.String("conversationId") != id) continue;
                    foreach (var item in change.Field("files").Items())
                        _files.Add(item.String("filePath"), FileReferenceKind.ChangedFile, _cwd, 0);
                }
            }
            catch (Exception ex) when (WorkBuddyAdapter.IsReadError(ex))
            { notices.Add(new("file_index_unreadable", "某个产物或文件变更索引暂不可读，已保留正文预览。")); }
        }
    }
}
