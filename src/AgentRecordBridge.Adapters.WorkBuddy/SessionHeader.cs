using System.Text.Json;
using AgentRecordBridge.AdapterSupport;

namespace AgentRecordBridge.Adapters.WorkBuddy;

internal sealed record SessionHeader(string Id, string Cwd, string Title, DateTimeOffset? Created)
{
    public static SessionHeader Read(string path, CancellationToken token)
    {
        var id = ""; var cwd = ""; var title = ""; var customTitle = ""; DateTimeOffset? created = null;
        using var input = new JsonlFile(path, 4L * 1024 * 1024, token);
        foreach (var line in input.Lines(token).Take(64))
        {
            if (line.Oversized || string.IsNullOrWhiteSpace(line.Text)) continue;
            try
            {
                using var json = JsonDocument.Parse(line.Text);
                var row = json.RootElement;
                var rowId = row.String("sessionId");
                if (rowId.Length > 0)
                {
                    if (id.Length > 0 && rowId != id) throw new InvalidDataException("会话身份不一致。");
                    id = rowId;
                }
                created ??= row.Time("timestamp");
                if (row.String("cwd").Length > 0) cwd = row.String("cwd");
                var type = row.String("type");
                if (type == "session-meta")
                {
                    var meta = row.Field("meta");
                    if (meta.String("cwd").Length > 0) cwd = meta.String("cwd");
                    foreach (var item in meta.Field("codebuddy.ai/sessionTitle").Items()) AcceptTitle(item);
                }
                AcceptTitle(row);
                if (title.Length == 0 && type == "message" && row.String("role") == "user")
                    title = row.Field("content").Items().FirstOrDefault(part => part.String("type") == "input_text").String("text");
            }
            catch (JsonException) { }
        }
        if (!StorePaths.IsSafeId(id) || !string.Equals(Path.GetFileNameWithoutExtension(path), id, StringComparison.Ordinal))
            throw new InvalidDataException("未找到与文件名匹配的 WorkBuddy 会话身份。");
        return new(id, cwd, customTitle.Length > 0 ? customTitle : title, created);

        void AcceptTitle(JsonElement row)
        {
            if (row.String("type") == "ai-title") title = row.String("aiTitle");
            if (row.String("type") == "custom-title") customTitle = row.String("customTitle");
        }
    }
}
