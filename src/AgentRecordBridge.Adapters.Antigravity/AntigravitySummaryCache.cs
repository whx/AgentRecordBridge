using System.Diagnostics;
using System.Text.Json;
using AgentRecordBridge.AdapterSupport;

namespace AgentRecordBridge.Adapters.Antigravity;

/// <summary>The Hub keeps a protobuf summary map as well as its SQLite search/list index.
/// Preserve every existing byte and unknown field; only append the new, verified identity.</summary>
internal sealed class AntigravitySummaryCache
{
    private readonly string _path;
    private readonly byte[]? _before;
    private readonly byte[] _after;
    private bool _published;

    public AntigravitySummaryCache(string root, string id, byte[] summary)
    {
        _path = Path.Combine(root, "agyhub_summaries_proto.pb");
        SnapshotFiles.AssertLocalFile(_path);
        if (File.Exists(_path))
        {
            if (new FileInfo(_path).Length > 32 * 1024 * 1024) throw new IOException("Antigravity 会话列表索引超过 32 MiB。");
            _before = File.ReadAllBytes(_path);
            if (ProtoMessage.Read(_before).Messages(1).Any(entry => entry.Text(1) == id))
                throw new IOException("Antigravity 会话列表中已有此身份，未覆盖。");
        }
        var entry = ProtoMessage.Write((1, ProtoMessage.Write((1, id), (2, summary))));
        if ((_before?.Length ?? 0) + entry.Length > 32 * 1024 * 1024) throw new IOException("Antigravity 会话列表索引超过 32 MiB。");
        _after = [.. _before ?? [], .. entry];
    }

    public void Publish()
    {
        if (!Matches(_before)) throw new IOException("Antigravity 会话列表在导入期间变化，请先退出 Antigravity 后重试。");
        Replace(_after); _published = true;
    }

    public void Rollback()
    {
        if (!_published) return;
        if (!Matches(_after)) throw new IOException("Antigravity 会话列表已被其他进程更改，保留现场，请检查导入回执。");
        if (_before is null) File.Delete(_path); else Replace(_before);
    }

    private bool Matches(byte[]? expected)
    {
        SnapshotFiles.AssertLocalFile(_path);
        if (expected is null) return !File.Exists(_path);
        return File.Exists(_path) && new FileInfo(_path).Length == expected.Length && File.ReadAllBytes(_path).AsSpan().SequenceEqual(expected);
    }

    private void Replace(byte[] bytes)
    {
        var temporary = _path + ".agentrecordbridge-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { file.Write(bytes); file.Flush(true); }
            File.Move(temporary, _path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static void RequireOffline(string root, CancellationToken token)
    {
        var daemon = Path.Combine(root, "daemon");
        if (!Directory.Exists(daemon)) return;
        StorePaths.RejectLinks(root, daemon);
        foreach (var file in Directory.EnumerateFiles(daemon, "*.json").Take(1000))
        {
            token.ThrowIfCancellationRequested();
            StorePaths.RejectLinks(root, file);
            if (new FileInfo(file).Length > 64 * 1024) throw new IOException("Antigravity 服务信息过大，不能确认目标是否已关闭。");
            using var json = JsonDocument.Parse(File.ReadAllBytes(file));
            var pid = json.RootElement.Int("pid");
            if (pid <= 0) continue;
            try
            {
                using var process = Process.GetProcessById(pid);
                if (!process.HasExited && (process.ProcessName.StartsWith("language_server", StringComparison.OrdinalIgnoreCase) ||
                    process.ProcessName.Equals("agy", StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("请先退出 Antigravity，再开始导入。它会缓存会话列表；关闭后导入可避免新记录被覆盖。完成后重新打开即可。");
            }
            catch (ArgumentException) { /* Stale discovery file; the native service already exited. */ }
            catch (InvalidOperationException) { /* Process exited during the check. */ }
        }
    }
}
