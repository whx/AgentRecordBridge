using System.Text.Json;
using AgentRecordBridge.AdapterSupport;
using AgentRecordBridge.Domain.Records;

namespace AgentRecordBridge.Adapters.Codex;

/// <summary>Opaque historical content in a closed native card, never a reconstructed execution.</summary>
internal static class ImportedToolHistory
{
    private const string Marker = "tool-history-v1";

    public static object Arguments(RecordEntry entry) => new
    {
        archiveOnly = true, importedFrom = "agentrecordbridge", importedContentKind = Marker,
        sourceToolLabel = entry.Label, originalStatusKnown = false,
        note = "历史记录已归档；原始执行状态以正文为准，不代表本机重新执行成功。",
    };

    public static object Item(RecordEntry entry, string id) => new
    {
        type = "DynamicToolCall", id, tool = "历史 · " + (entry.Label.Length > 120 ? entry.Label[..120] : entry.Label),
        arguments = Arguments(entry), status = "completed", success = (bool?)null,
        content_items = new[] { new { type = "inputText", text = entry.Text } },
    };

    public static bool TryRead(JsonElement item, out string label, out string text)
    {
        label = ""; text = "";
        var args = item.Field("arguments");
        var content = item.Field("content_items");
        if (args.String("importedFrom") != "agentrecordbridge" || args.String("importedContentKind") != Marker ||
            args.Field("archiveOnly").ValueKind != JsonValueKind.True || content.ValueKind != JsonValueKind.Array ||
            content.GetArrayLength() != 1 || content[0].String("type") != "inputText") return false;
        label = args.String("sourceToolLabel");
        text = content[0].String("text");
        return true;
    }
}
