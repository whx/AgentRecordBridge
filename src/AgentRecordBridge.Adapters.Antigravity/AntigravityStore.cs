using System.Globalization;
using System.Text.Json;
using AgentRecordBridge.AdapterSupport;
using AgentRecordBridge.Domain.Records;
using Microsoft.Data.Sqlite;

namespace AgentRecordBridge.Adapters.Antigravity;

internal static class AntigravityStore
{
    internal sealed record Summary(string Title, string Workspace, DateTimeOffset? Created, DateTimeOffset? Updated, bool Archived, bool Child);

    public static SqliteConnection Open(string path, bool write = false)
    {
        SnapshotFiles.AssertLocalFile(path);
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" }) SnapshotFiles.AssertLocalFile(path + suffix);
        if (!File.Exists(path)) throw new FileNotFoundException("Antigravity 数据库不存在。", path);
        // Read-only mode must not create WAL sidecars in the source. Cleanly closed WAL databases
        // are copied under a read-share guard before opening the copy instead (see Snapshot).
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path,
            Mode = write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly, Cache = SqliteCacheMode.Private,
            Pooling = false, DefaultTimeout = 2 }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA trusted_schema=OFF;" + (write ? "" : "PRAGMA query_only=ON;");
            command.ExecuteNonQuery();
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    public static string Snapshot(string source, string destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        SnapshotFiles.AssertLocalFile(source);
        if (!source.EndsWith(".db", StringComparison.OrdinalIgnoreCase)) return SnapshotFiles.Copy(source, destination, token);
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" }) SnapshotFiles.AssertLocalFile(source + suffix);
        if (new FileInfo(source).Length > SnapshotFiles.MaximumBytes) throw new IOException("Antigravity 数据库超过 256 MiB 上限。");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (File.Exists(destination)) throw new IOException("数据库快照已存在。");
        if (!File.Exists(source + "-wal") && !File.Exists(source + "-journal"))
        {
            // FileShare.Read excludes Windows native writers while taking a closed-database copy.
            using var guard = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (OperatingSystem.IsWindows() && !File.Exists(source + "-wal") && !File.Exists(source + "-journal"))
            {
                using var output = new FileStream(destination, FileMode.CreateNew);
                SnapshotFiles.CopyBytes(guard, output, guard.Length, token);
                return destination;
            }
        }
        if (IsWal(source) && (!File.Exists(source + "-wal") || !File.Exists(source + "-shm")))
            throw new IOException("Antigravity WAL 辅助文件不可用，请关闭会话写入或重新打开软件后重试。");
        using var input = Open(source);
        using var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destination, Pooling = false }.ToString());
        target.Open();
        // SQLite's online backup includes committed WAL pages in one consistent database.
        input.BackupDatabase(target);
        using var command = target.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=DELETE;";
        command.ExecuteNonQuery();
        token.ThrowIfCancellationRequested();
        if (new FileInfo(destination).Length > SnapshotFiles.MaximumBytes) throw new IOException("Antigravity 快照超过 256 MiB 上限。");
        return destination;
    }

    private static bool IsWal(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[20]; stream.ReadExactly(bytes); return bytes[18] == 2;
    }

    public static Dictionary<string, Summary> ReadIndex(string root, List<ReadNotice> notices, CancellationToken token)
    {
        var result = new Dictionary<string, Summary>(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(root, "conversation_summaries.db");
        try
        {
            if (File.Exists(path))
            {
                using var scratch = new AntigravityScratch();
                var copy = Snapshot(path, Path.Combine(scratch.Path, "index.db"), token);
                using var db = Open(copy);
                using var cmd = db.CreateCommand();
                cmd.CommandText = "SELECT substr(conversation_id,1,128),substr(title,1,241),substr(workspace_uris,1,16384),last_modified_time,substr(raw_summary,1,262144) FROM conversation_summaries LIMIT 10001";
                using var cancel = token.Register(cmd.Cancel);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if (result.Count >= 10000) throw new InvalidDataException("Antigravity 索引超过 10000 条上限。");
                    var id = reader.GetString(0);
                    if (!Guid.TryParseExact(id, "D", out _)) continue;
                    var summary = reader.IsDBNull(4) ? new Summary("", "", null, null, false, false) : FromSummary((byte[])reader.GetValue(4));
                    var title = reader.GetString(1);
                    var workspace = WorkspaceJson(reader.GetString(2));
                    var time = DateTimeOffset.TryParse(Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out var updated) ? updated : summary.Updated;
                    result[id] = summary with { Title = title.Length > 0 ? title : summary.Title,
                        Workspace = workspace.Length > 0 ? workspace : summary.Workspace, Updated = time };
                }
                return result;
            }
            var legacy = Path.Combine(root, "agyhub_summaries_proto.pb");
            if (File.Exists(legacy))
            {
                StorePaths.RejectLinks(root, legacy);
                if (new FileInfo(legacy).Length > 32 * 1024 * 1024) throw new InvalidDataException("Antigravity 旧索引过大。");
                foreach (var entry in ProtoMessage.Read(File.ReadAllBytes(legacy)).Messages(1))
                {
                    token.ThrowIfCancellationRequested();
                    var id = entry.Text(1);
                    if (Guid.TryParseExact(id, "D", out _) && result.Count < 10000) result[id] = FromSummary(entry.Data(2));
                }
            }
            else notices.Add(new("index_missing", "未找到可读取的 Antigravity 标题索引，将按本地会话文件扫描。", root));
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            token.ThrowIfCancellationRequested();
            notices.Add(new("index_unreadable", "Antigravity 索引暂不可读；按正文扫描，部分标题和归档状态可能不完整。", root));
        }
        return result;
    }

    public static Summary FromSummary(ReadOnlyMemory<byte> bytes)
    {
        var value = ProtoMessage.Read(bytes);
        var annotations = value.Message(15);
        var metadata = value.Message(17);
        var workspace = value.Messages(9).Select(w => w.Text(1)).FirstOrDefault() ?? "";
        return new(annotations.Text(1) is { Length: > 0 } title ? title : value.Text(1), LocalWorkspace(workspace),
            value.Timestamp(7), value.Timestamp(3), annotations.Number(4) != 0,
            metadata.Text(5).Length > 0 || metadata.Number(17) > 0 || value.Number(20) == 16);
    }

    public static (string Workspace, DateTimeOffset? Created) ReadIdentity(string snapshot, string id)
    {
        using var db = Open(snapshot);
        using var command = db.CreateCommand();
        command.CommandText = "SELECT cascade_id FROM trajectory_meta LIMIT 2";
        using (var reader = command.ExecuteReader())
            if (!reader.Read() || reader.GetString(0) != id || reader.Read()) throw new InvalidDataException("Antigravity 正文身份与文件名不一致。");
        command.CommandText = "SELECT substr(data,1,1048576) FROM trajectory_metadata_blob WHERE id='main'";
        var meta = ProtoMessage.Read(command.ExecuteScalar() is byte[] data ? data : []);
        return (LocalWorkspace(meta.Messages(1).Select(w => w.Text(1)).FirstOrDefault() ?? ""), meta.Timestamp(2));
    }

    public static void ValidateIndex(SqliteConnection db)
    {
        using var command = db.CreateCommand();
        command.CommandText = "PRAGMA table_info(conversation_summaries)";
        using var reader = command.ExecuteReader();
        var required = new HashSet<string>(["conversation_id", "title", "preview", "step_count", "last_modified_time", "workspace_uris",
            "status", "source", "last_user_input_time", "raw_summary"], StringComparer.Ordinal);
        var supplied = new HashSet<string>(required, StringComparer.Ordinal) { "app_data_dir" };
        while (reader.Read())
        {
            var name = reader.GetString(1);
            required.Remove(name);
            if (!supplied.Contains(name) && reader.GetInt32(3) != 0 && reader.IsDBNull(4) && reader.GetInt32(5) == 0)
                throw new IOException("Antigravity 索引新增了必填字段，暂不能安全注册会话：" + name);
        }
        if (required.Count > 0) throw new IOException("Antigravity 索引结构不支持导入，缺少字段：" + string.Join(", ", required));
    }

    public static string LocalWorkspace(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : value;
    private static string WorkspaceJson(string text)
    {
        try { using var doc = JsonDocument.Parse(text); return doc.RootElement.ValueKind == JsonValueKind.Array
            ? LocalWorkspace(doc.RootElement.EnumerateArray().FirstOrDefault(e => e.ValueKind == JsonValueKind.String).GetString() ?? "") : ""; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return ""; }
    }
    public static bool IsReadError(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or SqliteException or JsonException
        or ArgumentException or InvalidOperationException or OverflowException or FormatException;
}
