using System.Text.Json;
using AgentRecordBridge.Adapters.Antigravity;
using AgentRecordBridge.Domain.Records;
using AgentRecordBridge.Domain.Transfer;
using Microsoft.Data.Sqlite;

namespace AgentRecordBridge.Tests.Adapters;

/// <summary>Synthetic storage and protocol double only. Never discovers a native install or user home.</summary>
internal sealed class SyntheticAntigravity : IAntigravityNativeReader
{
    public string Version { get; set; } = "999.0.synthetic";
    public Func<AntigravityNativeHistory, AntigravityNativeHistory>? Transform { get; set; }
    public bool Fail { get; set; }
    public int Reads { get; private set; }
    public Task<AntigravityNativeHistory> ReadAsync(string snapshot, string id, string? title, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); Reads++;
        if (Fail) throw new IOException("synthetic native failure");
        using var db = AntigravityStore.Open(snapshot);
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA user_version";
        Assert.Equal(1L, command.ExecuteScalar());
        command.CommandText = "SELECT cascade_id FROM trajectory_meta"; Assert.Equal(id, command.ExecuteScalar());
        command.CommandText = "SELECT data FROM trajectory_metadata_blob WHERE id='main'";
        var metadataBytes = (byte[])command.ExecuteScalar()!;
        var meta = ProtoMessage.Read(metadataBytes);
        var workspace = meta.Message(1).Text(1);
        var time = meta.Timestamp(2)!.Value;
        var metadata = JsonSerializer.SerializeToElement(new { workspaces = new[] { new { workspaceFolderAbsoluteUri = workspace } }, createdAt = time.ToString("O") });
        command.CommandText = "SELECT idx,step_type,status,step_payload FROM steps ORDER BY idx";
        using var reader = command.ExecuteReader();
        var steps = new List<JsonElement>();
        while (reader.Read())
        {
            var row = ProtoMessage.Read((byte[])reader.GetValue(3));
            Assert.Equal((ulong)reader.GetInt32(1), row.Number(1));
            Assert.Equal(3, reader.GetInt32(2)); Assert.Equal(3UL, row.Number(4));
            var step = new Dictionary<string, object> { ["status"] = "CORTEX_STEP_STATUS_DONE",
                ["metadata"] = new { createdAt = row.Message(5).Timestamp(1)?.ToString("O"),
                    toolCall = new { name = row.Message(5).Message(4).Text(2), argumentsJson = row.Message(5).Message(4).Text(3) } } };
            switch (row.Number(1))
            {
                case 14:
                    step["type"] = "CORTEX_STEP_TYPE_USER_INPUT";
                    step["userInput"] = new { items = row.Message(19).Messages(3).Select(p => new { text = p.Text(1) }).ToArray() }; break;
                case 15:
                    step["type"] = "CORTEX_STEP_TYPE_PLANNER_RESPONSE";
                    step["plannerResponse"] = new { response = row.Message(20).Text(1), thinking = row.Message(20).Text(3) }; break;
                case 132:
                    step["type"] = "CORTEX_STEP_TYPE_GENERIC";
                    var result = row.Message(140).Message(2);
                    step["generic"] = new { result = new { result = result.Text(1),
                        metadata = result.Messages(2).ToDictionary(p => p.Text(1), p => p.Text(2)),
                        stepRenderInfo = new { title = result.Message(3).Text(1), markdown = result.Message(3).Text(2) } } }; break;
                default: throw new InvalidDataException("Unexpected synthetic step");
            }
            steps.Add(JsonSerializer.SerializeToElement(step));
        }
        var summary = ProtoMessage.Write((1, title ?? "synthetic"), (2, (ulong)steps.Count), (3, ProtoMessage.Time(time)),
            (4, id), (5, 1UL), (7, ProtoMessage.Time(time)), (9, ProtoMessage.Write((1, workspace))),
            (15, ProtoMessage.Write((1, title ?? "synthetic"))), (17, metadataBytes));
        var history = new AntigravityNativeHistory(id, "CASCADE_RUN_STATUS_IDLE", Version, metadata, steps, summary);
        return Task.FromResult(Transform?.Invoke(history) ?? history);
    }

    public static void CreateIndex(string root)
    {
        Directory.CreateDirectory(root);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(root, "conversation_summaries.db"), Pooling = false }.ToString());
        db.Open(); using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TABLE conversation_summaries(conversation_id TEXT PRIMARY KEY,title TEXT NOT NULL DEFAULT '',preview TEXT NOT NULL DEFAULT '',
                step_count INTEGER NOT NULL DEFAULT 0,last_modified_time DATETIME NOT NULL,workspace_uris TEXT NOT NULL,
                status TEXT NOT NULL DEFAULT '',source TEXT NOT NULL DEFAULT '',last_user_input_time DATETIME NOT NULL,raw_summary BLOB,
                parent_conversation_id TEXT NOT NULL DEFAULT '',app_data_dir TEXT NOT NULL DEFAULT '');
            """;
        command.ExecuteNonQuery();
    }

    public static NativeImportRequest Request(string root, IReadOnlyList<RecordEntry>? entries = null)
    {
        var id = Guid.NewGuid().ToString();
        entries ??= [new("u", RecordEntryKind.User, null, "用户", "synthetic question", 1),
            new("r", RecordEntryKind.Reasoning, null, "思考摘要", "synthetic reasoning summary", 2),
            new("t", RecordEntryKind.Tool, null, "合成工具", "New-Item SHOULD_NOT_EXECUTE\nexit 1", 3),
            new("a", RecordEntryKind.Assistant, null, "助手", "synthetic answer", 4)];
        var packed = new PackedRecord("synthetic", "antigravity", id, "合成会话", root, "synthetic", DateTimeOffset.Parse("2026-12-01T00:00:00Z"), DateTimeOffset.UtcNow, entries, [], [], []);
        return new(id, root, root, packed.Title, packed, entries);
    }
}
