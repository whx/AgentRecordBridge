using System.Text;
using System.Text.Json;
using AgentRecordBridge.AdapterSupport;
using AgentRecordBridge.Domain.Records;
using AgentRecordBridge.Domain.Transfer;

namespace AgentRecordBridge.Adapters.Codex;

public sealed partial class CodexAdapter
{
    private readonly ICodexNativeClient _native;
    public CodexAdapter() : this(new CodexNativeClient()) { }
    public CodexAdapter(ICodexNativeClient native) => _native = native;

    public async Task<ImportTarget> InspectTargetAsync(string root, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        root = NormalizeRoot(root);
        SnapshotFiles.AssertLocalFile(root);
        if (_native.FindExecutable() is null)
            return new("codex", root, false, "未找到 Codex 程序，请先安装或设置 AGENTRECORD_CODEX_EXE。");
        try
        {
            await _native.CheckCompatibilityAsync(cancellationToken);
            var version = "";
            try { version = await _native.GetVersionAsync(cancellationToken); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
                or InvalidOperationException or NotSupportedException) { }
            cancellationToken.ThrowIfCancellationRequested();
            var versionNote = string.IsNullOrWhiteSpace(version) ? "版本未识别" : $"版本 {version}";
            return new("codex", root, true,
                $"Codex app-server 连接检查通过（{versionNote}），不按精确版本号限制导入。" +
                "导入时会逐项核验原生消息、思考和工具记录；不迁移登录信息、权限或模型设置。",
                "codex-native-history-v2", NativeHistorySupport.Reasoning | NativeHistorySupport.Tools);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
            or JsonException or InvalidOperationException or NotSupportedException)
        { return new("codex", root, false, "Codex app-server 兼容性检查未通过：" + ex.Message); }
    }

    public async Task<NativeImportResult> ImportAsync(NativeImportRequest request, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(request.NativeId, out _)) throw new ArgumentException("导入 ID 无效。");
        var target = await InspectTargetAsync(request.Root, cancellationToken);
        if (!target.CanImport) throw new IOException(target.Description);
        target.RequireNativeHistory(request.Entries);
        SnapshotFiles.AssertLocalFile(request.Workspace);
        var created = request.Record.CreatedAt ?? DateTimeOffset.UtcNow;
        var folder = Path.Combine(target.Root, "sessions", created.ToString("yyyy"), created.ToString("MM"), created.ToString("dd"));
        SnapshotFiles.AssertLocalFile(folder);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"rollout-{created:yyyy-MM-ddTHH-mm-ss}-{request.NativeId}.jsonl");
        var temporary = path + ".tmp";
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                long ordinal = 0;
                await Row("session_meta", new { id = request.NativeId, timestamp = created, cwd = request.Workspace,
                    originator = "agentrecordbridge", cli_version = "AgentRecordBridge/0.1", source = "cli", model_provider = "openai",
                    history_mode = "paginated" }, created);
                string? turn = null;
                foreach (var entry in request.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var time = entry.Timestamp ?? created;
                    var user = entry.Kind == RecordEntryKind.User;
                    if (user || turn is null)
                    {
                        if (turn is not null) await Row("event_msg", new { type = "task_complete", turn_id = turn }, time);
                        turn = Guid.NewGuid().ToString();
                        await Row("event_msg", new { type = "task_started", turn_id = turn, model_context_window = (int?)null }, time);
                    }
                    var itemId = Guid.NewGuid().ToString();
                    object item;
                    if (entry.Kind == RecordEntryKind.Reasoning)
                    {
                        item = new { type = "Reasoning", id = itemId, summary_text = new[] { entry.Text }, raw_content = Array.Empty<string>() };
                        await Row("response_item", new { type = "reasoning", id = itemId,
                            summary = new[] { new { type = "summary_text", text = entry.Text } } }, time);
                    }
                    else if (entry.Kind == RecordEntryKind.Tool)
                    {
                        item = ImportedToolHistory.Item(entry, itemId);
                        // A closed, inert history pair supplies context without registering or invoking a tool.
                        await Row("response_item", new { type = "function_call", call_id = itemId,
                            name = "agentrecordbridge_history", arguments = JsonSerializer.Serialize(ImportedToolHistory.Arguments(entry)) }, time);
                        await Row("response_item", new { type = "function_call_output", call_id = itemId, output = entry.Text }, time);
                    }
                    else
                    {
                        var text = HistoryText.ForMessage(entry);
                        item = user
                            ? new { type = "UserMessage", id = itemId, content = new[] { new { type = "text", text } } }
                            : (object)new { type = "AgentMessage", id = itemId, content = new[] { new { type = "Text", text } }, phase = "final_answer" };
                        await Row("response_item", new { type = "message", role = user ? "user" : "assistant",
                            content = new[] { new { type = user ? "input_text" : "output_text", text } },
                            phase = user ? null : "final_answer" }, time);
                    }
                    await Row("event_msg", new { type = "item_completed", thread_id = request.NativeId, turn_id = turn, item,
                        completed_at_ms = time.ToUnixTimeMilliseconds() }, time);
                }
                if (turn is not null) await Row("event_msg", new { type = "task_complete", turn_id = turn }, request.Record.UpdatedAt);
                await writer.FlushAsync(cancellationToken);
                stream.Flush(true);
                async Task Row(string type, object payload, DateTimeOffset timestamp) =>
                    await writer.WriteLineAsync(JsonSerializer.Serialize(new { timestamp, type, payload, ordinal = ordinal++ }).AsMemory(), cancellationToken);
            }
            File.Move(temporary, path, false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        // If registration fails the new file is deliberately retained with the application's
        // pending receipt. Do not pretend that a cross-store transaction can be rolled back.
        await _native.RegisterAsync(target.Root, path, request.NativeId, request.Workspace, request.Title, request.Entries, cancellationToken);
        return new(request.NativeId, path, "Codex 已注册并成功读取历史。重新打开 Codex 可查看；续聊行为仍需实际使用验证。");
    }
}
