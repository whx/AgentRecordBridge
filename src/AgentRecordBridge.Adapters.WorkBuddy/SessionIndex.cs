using AgentRecordBridge.AdapterSupport;
using AgentRecordBridge.Domain.Records;
using Microsoft.Data.Sqlite;

namespace AgentRecordBridge.Adapters.WorkBuddy;

internal sealed record IndexedSession(string Id, string Cwd, string Title, DateTimeOffset? Created,
    DateTimeOffset? Updated, bool Deleted);

internal static class SessionIndex
{
    public static Dictionary<string, IndexedSession>? Read(string root, List<ReadNotice> notices, CancellationToken token)
    {
        var path = Path.Combine(root, "workbuddy.db");
        if (!File.Exists(path))
        {
            notices.Add(new("index_missing", "未找到 WorkBuddy 会话索引，按本地正文扫描；无法确认删除状态。"));
            return null;
        }
        FileStream? offlineGuard = null;
        try
        {
            StorePaths.RejectLinks(root, path);
            foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
                if (File.Exists(path + suffix)) StorePaths.RejectLinks(root, path + suffix);
            var dataSource = path;
            // Do not create WAL support files in the source directory.
            using (var header = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var bytes = new byte[20];
                header.ReadExactly(bytes);
                if (bytes[18] == 2 && (!File.Exists(path + "-wal") || !File.Exists(path + "-shm")))
                {
                    // On Windows a held read-only share prevents native writers from
                    // opening this cleanly closed database while immutable mode reads it.
                    // Never use immutable mode when uncheckpointed WAL data exists.
                    if (!OperatingSystem.IsWindows() || File.Exists(path + "-wal") || File.Exists(path + "-shm"))
                        throw new IOException("WAL 索引辅助文件不可用。");
                    offlineGuard = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (File.Exists(path + "-wal") || File.Exists(path + "-shm"))
                        throw new IOException("索引状态已变化，请刷新。");
                    dataSource = new Uri(path).AbsoluteUri + "?immutable=1";
                }
            }
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = dataSource, Mode = SqliteOpenMode.ReadOnly, Cache = SqliteCacheMode.Private,
                Pooling = false, DefaultTimeout = 1,
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA query_only=ON; PRAGMA trusted_schema=OFF;";
            command.ExecuteNonQuery();
            // Query fixed columns only; credentials and unrelated tables are never requested.
            command.CommandText = "SELECT substr(id, 1, 129), substr(cwd, 1, 4096), substr(COALESCE(NULLIF(custom_title, ''), title, ''), 1, 241), created_at, updated_at, deleted_at FROM sessions LIMIT 10001";
            using var registration = token.Register(command.Cancel);
            using var reader = command.ExecuteReader();
            var result = new Dictionary<string, IndexedSession>(StringComparer.Ordinal);
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if (result.Count >= 10000) throw new InvalidDataException("会话索引超出读取上限。");
                var id = reader.GetString(0);
                if (!StorePaths.IsSafeId(id)) continue;
                result[id] = new(id, reader.GetString(1), reader.GetString(2), Time(3), Time(4),
                    !reader.IsDBNull(5) && reader.GetInt64(5) >= 0);
            }
            return result;

            DateTimeOffset? Time(int column)
            {
                if (reader.IsDBNull(column)) return null;
                try { return DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(column)); }
                catch (ArgumentOutOfRangeException) { return null; }
            }
        }
        catch (Exception ex) when (ex is SqliteException or IOException or InvalidDataException or UnauthorizedAccessException or InvalidCastException or FormatException)
        {
            token.ThrowIfCancellationRequested();
            notices.Add(new("index_unreadable", "WorkBuddy 索引暂不可读或格式不支持，按本地正文扫描；标题及删除状态可能不完整。"));
            return null;
        }
        finally { offlineGuard?.Dispose(); }
    }
}
