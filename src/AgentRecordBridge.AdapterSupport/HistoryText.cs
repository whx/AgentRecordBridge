using AgentRecordBridge.Domain.Records;

namespace AgentRecordBridge.AdapterSupport;

/// <summary>Readable fallback for entry types a target does not render natively.</summary>
internal static class HistoryText
{
    public static string ForMessage(RecordEntry entry) => entry.Kind switch
    {
        RecordEntryKind.User or RecordEntryKind.Assistant => entry.Text,
        _ => $"[历史{entry.Kind switch { RecordEntryKind.Tool => "工具记录", RecordEntryKind.Reasoning => "思考摘要", _ => "上下文摘要" }} · {entry.Label}]\n{entry.Text}",
    };
}
