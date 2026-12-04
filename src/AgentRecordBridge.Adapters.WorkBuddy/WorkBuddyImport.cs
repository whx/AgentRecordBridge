using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentRecordBridge.AdapterSupport;
using AgentRecordBridge.Domain.Records;
using AgentRecordBridge.Domain.Transfer;
using Microsoft.Data.Sqlite;

namespace AgentRecordBridge.Adapters.WorkBuddy;

public sealed partial class WorkBuddyAdapter
{
    private readonly IWorkBuddyInstallation _installation;
    public WorkBuddyAdapter() : this(new WorkBuddyInstallation()) { }
    public WorkBuddyAdapter(IWorkBuddyInstallation installation) => _installation = installation;
    private string VersionNote()
    {
        string? version;
        try { version = _installation.Version(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
            or System.Security.SecurityException or InvalidOperationException or NotSupportedException)
        { version = null; }
        return version is "5.11.3" or "5.11.3.0"
            ? "已验证 WorkBuddy 5.11.3 的原生历史读取。"
            : string.IsNullOrWhiteSpace(version)
                ? "未检测到 WorkBuddy 版本，按数据结构兼容方式导入；原生显示仍需在目标软件中核对。"
                : $"WorkBuddy {version} 按数据结构兼容方式导入；该版本尚未做原生读取验证。";
    }
    public Task<ImportTarget> InspectTargetAsync(string root, CancellationToken cancellationToken) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        root = StorePaths.NormalizeRoot(root);
        try
        {
            using var connection = OpenTarget(root, readOnly: true);
            ValidateSchema(connection);
            _ = GetOwner(connection);
            return new ImportTarget("workbuddy", root, true,
                "目标数据结构检查通过。思考与工具记录写入原生思考块和历史工具卡片。" + VersionNote() + "导入完成后需重启刷新列表。",
                "workbuddy-native-tools-v3", NativeHistorySupport.Reasoning | NativeHistorySupport.Tools);
        }
        catch (Exception ex) when (ex is IOException or SqliteException or InvalidDataException)
        { return new ImportTarget("workbuddy", root, false, ex.Message); }
    }, cancellationToken);

    public Task<NativeImportResult> ImportAsync(NativeImportRequest request, CancellationToken cancellationToken) => Task.Run(() =>
    {
        if (!Guid.TryParse(request.NativeId, out _)) throw new ArgumentException("导入 ID 无效。");
        var root = StorePaths.NormalizeRoot(request.Root);
        SnapshotFiles.AssertLocalFile(request.Workspace);
        var key = Regex.Replace(Regex.Replace(request.Workspace, @"[/\\:]", "-"), "-+", "-").Trim('-');
        if (Encoding.UTF8.GetByteCount(key) > 255) throw new IOException("恢复目录路径过长，请选择较短的目录。");
        var folder = Path.Combine(root, "projects", key);
        SnapshotFiles.AssertLocalFile(folder);
        var path = Path.Combine(folder, request.NativeId + ".jsonl");
        using var connection = OpenTarget(root, readOnly: false);
        ValidateSchema(connection);
        using var transaction = connection.BeginTransaction();
        var owner = GetOwner(connection, transaction);
        var versionNote = VersionNote();
        Directory.CreateDirectory(folder);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var created = (request.Record.CreatedAt ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();
        var committed = false;
        var bodyCreated = false;
        try
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                bodyCreated = true;
                Row(new { type = "session-meta", id = request.NativeId + "-meta", sessionId = request.NativeId, timestamp = created,
                    meta = new { cwd = request.Workspace, importedFrom = "agentrecordbridge", importSourceKey = request.Record.Key } });
                Row(new { type = "custom-title", id = request.NativeId + "-title", sessionId = request.NativeId, customTitle = request.Title, timestamp = created });
                string? parentId = null;
                var requestId = Guid.NewGuid().ToString();
                var hasTurn = false;
                var lastTimestamp = created;
                foreach (var entry in request.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var id = Guid.NewGuid().ToString("N");
                    var user = entry.Kind == RecordEntryKind.User;
                    if (user)
                    {
                        if (hasTurn) CloseTurn();
                        requestId = Guid.NewGuid().ToString();
                    }
                    hasTurn = true;
                    lastTimestamp = (entry.Timestamp ?? request.Record.CreatedAt ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();
                    if (entry.Kind == RecordEntryKind.Tool)
                    {
                        parentId = ImportedToolHistory.Write(entry, request, requestId, parentId, lastTimestamp, Row);
                        continue;
                    }
                    if (entry.Kind == RecordEntryKind.Reasoning)
                    {
                        // WorkBuddy's native history reader projects rawContent.reasoning_text
                        // into agent_thought_chunk. Copy only the already exported display summary;
                        // never invent provider signatures or import encrypted/raw model reasoning.
                        Row(new { type = "reasoning", id, sessionId = request.NativeId, cwd = request.Workspace, parentId,
                            timestamp = (entry.Timestamp ?? request.Record.CreatedAt ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds(),
                            content = new[] { new { type = "input_text", text = entry.Text } },
                            rawContent = new[] { new { type = "reasoning_text", text = entry.Text } }, status = "completed",
                            providerData = new { conversationRequestId = requestId, importedFrom = "agentrecordbridge",
                                sourceAgent = request.Record.AgentId, importedContentKind = "display-reasoning-summary" } });
                        parentId = id;
                        continue;
                    }
                    var text = HistoryText.ForMessage(entry);
                    Row(new { type = "message", id, sessionId = request.NativeId, cwd = request.Workspace, parentId,
                        role = user ? "user" : "assistant", timestamp = (entry.Timestamp ?? request.Record.CreatedAt ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds(),
                        content = new[] { new { type = user ? "input_text" : "output_text", text } }, status = "completed",
                        providerData = new { conversationRequestId = requestId, importedFrom = "agentrecordbridge" } });
                    parentId = id;
                }
                if (hasTurn) CloseTurn();
                writer.Flush();
                stream.Flush(true);
                void Row(object value) => writer.WriteLine(JsonSerializer.Serialize(value));
                void CloseTurn()
                {
                    // Native replay otherwise leaves tool-only or reasoning-only historical
                    // turns streaming. This closes the imported view, not a live model run.
                    var id = Guid.NewGuid().ToString("N");
                    Row(new { type = "acp-terminal-state", id, sessionId = request.NativeId, cwd = request.Workspace,
                        parentId, timestamp = lastTimestamp, status = "completed", stopReason = "end_turn",
                        providerData = new { conversationRequestId = requestId, importedFrom = "agentrecordbridge",
                            importedContentKind = "archive-turn-end" } });
                    parentId = id;
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO sessions(id,cwd,user_id,title,custom_title,status,created_at,updated_at,last_activity_at,transport,session_settings,permission_mode)
                VALUES($id,$cwd,$owner,$title,$title,'completed',$created,$now,$now,'local',$settings,'default');
                INSERT OR IGNORE INTO workspaces(path,last_opened_at) VALUES($cwd,$now);
                """;
            command.Parameters.AddWithValue("$id", request.NativeId);
            command.Parameters.AddWithValue("$cwd", request.Workspace);
            command.Parameters.AddWithValue("$owner", owner);
            command.Parameters.AddWithValue("$title", request.Title);
            command.Parameters.AddWithValue("$created", created);
            command.Parameters.AddWithValue("$now", now);
            command.Parameters.AddWithValue("$settings", JsonSerializer.Serialize(new { importSourceKey = request.Record.Key }));
            command.ExecuteNonQuery();
            VerifyWrittenHistory(root, path, request, cancellationToken);
            VerifyIndex(connection, transaction, request, owner);
            cancellationToken.ThrowIfCancellationRequested();
            transaction.Commit();
            committed = true;
            return new NativeImportResult(request.NativeId, path, "WorkBuddy 会话已写入，并通过本工具的历史与索引回读校验。" + versionNote +
                "重启 WorkBuddy 后查看；未发送模型请求或执行历史命令。");
        }
        finally
        {
            if (!committed)
            {
                transaction.Rollback();
                if (bodyCreated && File.Exists(path)) File.Delete(path);
            }
        }
    }, cancellationToken);

    private static SqliteConnection OpenTarget(string root, bool readOnly)
    {
        var path = Path.Combine(root, "workbuddy.db");
        if (!File.Exists(path)) throw new IOException("请先在目标 WorkBuddy 登录并创建一条本地会话。");
        SnapshotFiles.AssertLocalFile(path);
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
            SnapshotFiles.AssertLocalFile(path + suffix);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = path, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
            Cache = SqliteCacheMode.Private, Pooling = false, DefaultTimeout = 3 }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA trusted_schema=OFF;";
            command.ExecuteNonQuery();
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    private static string GetOwner(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT DISTINCT user_id FROM sessions WHERE user_id IS NOT NULL AND user_id <> '' LIMIT 2";
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new IOException("目标 WorkBuddy 尚无本地账户会话，请先登录并创建一条记录。");
        var owner = reader.GetString(0);
        if (reader.Read()) throw new IOException("目标目录含多个 WorkBuddy 账户，暂不自动决定导入账户。");
        return owner;
    }

    private static void ValidateSchema(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT type FROM sqlite_master WHERE name IN ('sessions','workspaces')";
        using (var types = command.ExecuteReader())
            while (types.Read()) if (types.GetString(0) != "table") throw new IOException("目标索引必须为原生数据表。");
        ValidateTable("sessions", ["id", "cwd", "user_id", "title", "custom_title", "status", "created_at",
            "updated_at", "last_activity_at", "deleted_at", "transport", "session_settings", "permission_mode"],
            ["id", "cwd", "user_id", "title", "custom_title", "status", "created_at", "updated_at", "last_activity_at",
                "transport", "session_settings", "permission_mode"]);
        ValidateTable("workspaces", ["path", "last_opened_at"], ["path", "last_opened_at"]);
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='trigger' AND tbl_name IN ('sessions','workspaces')";
        if (Convert.ToInt64(command.ExecuteScalar()) != 0) throw new IOException("目标索引包含未知触发器，停止导入。");

        void ValidateTable(string table, string[] required, string[] written)
        {
            // Table names are fixed above, never taken from imported content.
            command.CommandText = $"PRAGMA table_xinfo({table})";
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var name = reader.GetString(1);
                columns.Add(name);
                var generated = reader.GetInt32(6) != 0;
                if (written.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    if (generated) throw new IOException($"WorkBuddy 索引字段不可写：{table}.{name}");
                }
                else if (!generated && reader.GetInt32(3) != 0 && reader.IsDBNull(4))
                    throw new IOException($"WorkBuddy 索引新增了无默认值的必填字段：{table}.{name}");
            }
            foreach (var name in required)
                if (!columns.Contains(name)) throw new IOException($"WorkBuddy 索引结构不受支持，缺少字段：{table}.{name}");
        }
    }

    private static void VerifyWrittenHistory(string root, string path, NativeImportRequest request, CancellationToken token)
    {
        var header = SessionHeader.Read(path, token);
        if (header.Id != request.NativeId) throw new IOException("WorkBuddy 写入后会话身份不匹配。");
        var history = SessionPreview.Read(root, path, header, request.Workspace, [], token, full: true);
        SnapshotFiles.RequireComplete(history.Notices);
        if (history.IsPartial || history.Entries.Count != request.Entries.Count)
            throw new IOException("WorkBuddy 写入后历史不完整，已停止提交。");
        for (var i = 0; i < request.Entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var expected = request.Entries[i];
            var actual = history.Entries[i];
            var kind = expected.Kind == RecordEntryKind.Compaction ? RecordEntryKind.Assistant : expected.Kind;
            var text = expected.Kind switch {
                RecordEntryKind.User => UserMessageEnvelope.Project(expected.Text),
                RecordEntryKind.Reasoning or RecordEntryKind.Tool => expected.Text,
                _ => HistoryText.ForMessage(expected),
            };
            if (actual.Kind != kind || actual.Text != text || expected.Kind == RecordEntryKind.Tool && actual.Label != expected.Label)
                throw new IOException($"WorkBuddy 写入后第 {i + 1} 条历史的类型或正文不匹配，已停止提交。");
        }
    }

    private static void VerifyIndex(SqliteConnection connection, SqliteTransaction transaction, NativeImportRequest request, string owner)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT cwd,user_id,custom_title,status FROM sessions WHERE id=$id";
        command.Parameters.AddWithValue("$id", request.NativeId);
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read() || reader.GetString(0) != request.Workspace || reader.GetString(1) != owner ||
                reader.GetString(2) != request.Title || reader.GetString(3) != "completed" || reader.Read())
                throw new IOException("WorkBuddy 写入后会话索引不匹配，已停止提交。");
        }
        command.CommandText = "SELECT COUNT(*) FROM workspaces WHERE path=$cwd";
        command.Parameters.Clear();
        command.Parameters.AddWithValue("$cwd", request.Workspace);
        if (Convert.ToInt64(command.ExecuteScalar()) != 1) throw new IOException("WorkBuddy 工作区索引未成功登记，已停止提交。");
    }
}
