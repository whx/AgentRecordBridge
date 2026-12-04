using System.Text.Json;
using AgentRecordBridge.AdapterSupport;
using AgentRecordBridge.Domain.Records;
using AgentRecordBridge.Domain.Transfer;

namespace AgentRecordBridge.Adapters.WorkBuddy;

/// <summary>A terminal native history card, not a fabricated replay of a source tool invocation.</summary>
internal static class ImportedToolHistory
{
    private const string Marker = "tool-history-v1";

    public static string Write(RecordEntry entry, NativeImportRequest request, string requestId,
        string? parentId, long timestamp, Action<object> write)
    {
        var callId = Guid.NewGuid().ToString("N");
        var resultId = Guid.NewGuid().ToString("N");
        var label = string.IsNullOrWhiteSpace(entry.Label) ? "工具调用" : entry.Label;
        var name = "历史 · " + (label.Length > 120 ? label[..120] + "…" : label);
        var metadata = new { conversationRequestId = requestId, importedFrom = "agentrecordbridge",
            importedContentKind = Marker, sourceAgent = request.Record.AgentId, sourceEntryId = entry.Id,
            sourceToolLabel = label, originalStatusKnown = false };
        // v1 packages retain tool display text but not reliably separated arguments,
        // results or terminal status. Keep every byte of that display text in the card.
        var arguments = JsonSerializer.Serialize(new {
            archiveOnly = true, sourceTool = label, note = "历史记录已归档；原始执行状态以正文为准，不代表本机重新执行成功。" });
        write(new { type = "function_call", id = callId, callId, name, arguments,
            sessionId = request.NativeId, cwd = request.Workspace, parentId, timestamp,
            status = "completed", providerData = metadata });
        write(new { type = "function_call_result", id = resultId, callId, name,
            output = new { type = "text", text = entry.Text },
            sessionId = request.NativeId, cwd = request.Workspace, parentId = callId, timestamp,
            status = "completed", providerData = metadata });
        return resultId;
    }

    public static string? TryReadLabel(JsonElement row)
    {
        var data = row.Field("providerData");
        if (data.String("importedFrom") != "agentrecordbridge" || data.String("importedContentKind") != Marker)
            return null;
        var label = data.String("sourceToolLabel");
        return string.IsNullOrWhiteSpace(label) ? null : label;
    }
}
