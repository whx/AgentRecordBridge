using System.Text.Json;
using AgentRecordBridge.Domain.Records;
using AgentRecordBridge.Domain.Transfer;
using Microsoft.Data.Sqlite;

namespace AgentRecordBridge.Adapters.Antigravity;

internal static class AntigravityWriter
{
    public static void Write(string path, NativeImportRequest request, CancellationToken token)
    {
        if (File.Exists(path)) throw new IOException("Antigravity 导入快照已存在。");
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        using var transaction = db.BeginTransaction();
        using var command = db.CreateCommand(); command.Transaction = transaction;
        command.CommandText = """
            PRAGMA user_version=1;
            CREATE TABLE trajectory_meta(trajectory_id TEXT PRIMARY KEY,cascade_id TEXT,trajectory_type INTEGER,source INTEGER);
            CREATE TABLE steps(idx INTEGER PRIMARY KEY,step_type INTEGER NOT NULL DEFAULT 0,status INTEGER NOT NULL DEFAULT 0,
                has_subtrajectory NUMERIC NOT NULL DEFAULT false,metadata BLOB,error_details BLOB,permissions BLOB,
                task_details BLOB,render_info BLOB,step_payload BLOB,step_format INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE gen_metadata(idx INTEGER PRIMARY KEY,data BLOB,size INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE executor_metadata(idx INTEGER PRIMARY KEY,data BLOB);
            CREATE TABLE parent_references(idx INTEGER PRIMARY KEY,data BLOB);
            CREATE TABLE trajectory_metadata_blob(id TEXT PRIMARY KEY DEFAULT 'main',data BLOB);
            CREATE TABLE battle_mode_infos(idx INTEGER PRIMARY KEY,data BLOB);
            INSERT INTO trajectory_meta VALUES($id,$id,4,18);
            """;
        command.Parameters.AddWithValue("$id", request.NativeId); command.ExecuteNonQuery();
        var created = request.Record.CreatedAt ?? DateTimeOffset.UtcNow;
        var workspace = new Uri(Path.GetFullPath(request.Workspace)).AbsoluteUri;
        var metadata = ProtoMessage.Write((1, ProtoMessage.Write((1, workspace))), (2, ProtoMessage.Time(created)), (7, workspace));
        command.Parameters.Clear(); command.CommandText = "INSERT INTO trajectory_metadata_blob VALUES('main',$data)";
        command.Parameters.AddWithValue("$data", metadata); command.ExecuteNonQuery();
        for (var index = 0; index < request.Entries.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var entry = request.Entries[index];
            var time = ProtoMessage.Time(entry.Timestamp ?? created);
            byte[] payload; int type, field;
            var stepMetadata = ProtoMessage.Write((1, time), (8, time));
            switch (entry.Kind)
            {
                case RecordEntryKind.User:
                    type = 14; field = 19; payload = ProtoMessage.Write((3, ProtoMessage.Write((1, entry.Text)))); break;
                case RecordEntryKind.Reasoning:
                    type = 15; field = 20; payload = ProtoMessage.Write((3, entry.Text)); break;
                case RecordEntryKind.Assistant:
                    type = 15; field = 20; payload = ProtoMessage.Write((1, entry.Text)); break;
                case RecordEntryKind.Tool:
                case RecordEntryKind.Compaction:
                    type = 132; field = 140;
                    stepMetadata = ProtoMessage.Write((1, time), (8, time), (4, ProtoMessage.Write(
                        (1, "arb-history-" + index), (2, AntigravityHistory.ArchiveTool), (3, "{}"))));
                    // A terminal generic display card, never an executable run_command or fabricated exit code.
                    var result = ProtoMessage.Write((1, entry.Text),
                        (2, ProtoMessage.Write((1, "arb_format"), (2, "1"))),
                        (2, ProtoMessage.Write((1, "arb_label"), (2, entry.Label))),
                        (2, ProtoMessage.Write((1, "arb_kind"), (2, entry.Kind.ToString()))),
                        (3, ProtoMessage.Write((1, "历史记录 · " + entry.Label), (2, entry.Text))));
                    payload = ProtoMessage.Write((2, result)); break;
                default: throw new NotSupportedException("Antigravity 尚不支持此历史类型。");
            }
            var step = ProtoMessage.Write((1, (ulong)type), (4, 3UL), (5, stepMetadata), (field, payload));
            command.Parameters.Clear();
            command.CommandText = "INSERT INTO steps(idx,step_type,status,metadata,step_payload) VALUES($idx,$type,3,$metadata,$payload)";
            command.Parameters.AddWithValue("$idx", index); command.Parameters.AddWithValue("$type", type);
            command.Parameters.AddWithValue("$metadata", stepMetadata); command.Parameters.AddWithValue("$payload", step);
            command.ExecuteNonQuery();
        }
        token.ThrowIfCancellationRequested(); transaction.Commit();
    }

    public static void Verify(NativeImportRequest request, AntigravityNativeHistory history)
    {
        if (history.NativeId != request.NativeId || history.Status != "CASCADE_RUN_STATUS_IDLE" || history.HasParentReferences ||
            history.Steps.Count != request.Entries.Count || history.Steps.Any(s => s.Text("status") != "CORTEX_STEP_STATUS_DONE"))
            throw new InvalidDataException("Antigravity 原生回读未确认完整、已结束的历史；没有注册目标会话。");
        var projected = AntigravityHistory.Project(history, request.Workspace, null, 0, true).Entries;
        if (projected.Count != request.Entries.Count) throw new InvalidDataException("Antigravity 原生回读丢失了历史项。");
        for (var i = 0; i < projected.Count; i++)
        {
            var actual = projected[i]; var expected = request.Entries[i];
            if (actual.Kind != expected.Kind || actual.Text != expected.Text ||
                (expected.Kind is RecordEntryKind.Tool or RecordEntryKind.Compaction && actual.Label != expected.Label))
                throw new InvalidDataException("Antigravity 原生回读改变了历史类型、顺序或内容。");
        }
        var summary = AntigravityStore.FromSummary(history.Summary);
        if (summary.Title != request.Title || summary.Child || summary.Archived ||
            !string.Equals(Path.TrimEndingDirectorySeparator(summary.Workspace), Path.TrimEndingDirectorySeparator(request.Workspace),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("Antigravity 原生索引标题或工作目录不匹配。");
    }

    public static void Register(SqliteConnection db, SqliteTransaction transaction, NativeImportRequest request, AntigravityNativeHistory history)
    {
        var now = DateTimeOffset.UtcNow.ToString("O");
        using var command = db.CreateCommand(); command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO conversation_summaries(conversation_id,title,preview,step_count,last_modified_time,workspace_uris,status,source,last_user_input_time,raw_summary)
            VALUES($id,$title,$preview,$count,$now,$workspaces,'CASCADE_RUN_STATUS_IDLE','CORTEX_TRAJECTORY_SOURCE_JETBOX',$now,$summary)
            """;
        command.Parameters.AddWithValue("$id", request.NativeId); command.Parameters.AddWithValue("$title", request.Title);
        command.Parameters.AddWithValue("$preview", request.Title); command.Parameters.AddWithValue("$count", request.Entries.Count);
        command.Parameters.AddWithValue("$now", now); command.Parameters.AddWithValue("$workspaces", JsonSerializer.Serialize(new[] { new Uri(Path.GetFullPath(request.Workspace)).AbsoluteUri }));
        command.Parameters.AddWithValue("$summary", history.Summary); command.ExecuteNonQuery();
        command.Parameters.Clear(); command.CommandText = "SELECT raw_summary FROM conversation_summaries WHERE conversation_id=$id";
        command.Parameters.AddWithValue("$id", request.NativeId);
        if (command.ExecuteScalar() is not byte[] saved || !saved.AsSpan().SequenceEqual(history.Summary))
            throw new InvalidDataException("Antigravity 索引写入回读失败。");
    }
}
