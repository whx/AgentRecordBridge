using System.Text.Json;
using System.Text.Json.Nodes;
using AgentRecordBridge.AdapterSupport;
using AgentRecordBridge.Domain.Records;
using AgentRecordBridge.Domain.Transfer;

namespace AgentRecordBridge.Adapters.Dsh;

internal sealed class DshWorkspace
{
    private readonly string _path;
    private readonly byte[]? _before;
    private readonly JsonObject _value;
    public DshWorkspace(string root)
    {
        _path = Path.Combine(root, "storages", "workspace.json");
        SnapshotFiles.AssertLocalFile(_path);
        if (File.Exists(_path))
        {
            if (new FileInfo(_path).Length > 16 * 1024 * 1024) throw new IOException("dsh 工作区索引过大。");
            _before = File.ReadAllBytes(_path);
            _value = JsonNode.Parse(_before)?.AsObject() ?? throw new InvalidDataException("dsh 工作区索引为空。");
            Validate(_value);
        }
        else _value = JsonSerializer.SerializeToNode(new { unit = new { name = "workspace", version = 2 },
            global = new { initialized = true, workspaceIds = Array.Empty<string>(), archivedSessionIds = Array.Empty<string>(), pinnedSessionIds = Array.Empty<string>() },
            tables = new { workspaces = new Dictionary<string, object>() } })!.AsObject();
    }
    private static void Validate(JsonObject value)
    {
        if (value["unit"]?["name"]?.GetValue<string>() != "workspace" || value["unit"]?["version"]?.GetValue<int>() != 2 ||
            value["global"] is not JsonObject global || global["workspaceIds"] is not JsonArray ids ||
            global["initialized"]?.GetValue<bool>() != true || global["pendingMutation"] is not null ||
            value["tables"]?["workspaces"] is not JsonObject records)
            throw new IOException("dsh 工作区结构不兼容或有未完成操作，请先打开 dsh 完成初始化后再关闭。");
        var seen = new HashSet<string>(); var sessions = new HashSet<string>();
        foreach (var id in ids)
        {
            var key = id?.GetValue<string>() ?? throw new IOException("dsh 工作区 ID 为空。");
            if (!seen.Add(key) || records[key] is not JsonObject record || record["path"] is not JsonValue || record["sessionIds"] is not JsonArray owned)
                throw new IOException("dsh 工作区索引不一致。");
            foreach (var session in owned) if (!sessions.Add(session!.GetValue<string>())) throw new IOException("dsh 会话重复归属工作区。");
        }
        if (seen.Count != records.Count) throw new IOException("dsh 工作区顺序与索引不一致。");
    }
    public byte[] Register(NativeImportRequest request)
    {
        var records = _value["tables"]!["workspaces"]!.AsObject();
        if (records.Any(p => p.Value!["sessionIds"]!.AsArray().Any(id => id!.GetValue<string>() == request.NativeId)))
            throw new IOException("dsh 工作区中已有此会话，未覆盖。");
        var existing = records.FirstOrDefault(p => string.Equals(p.Value!["path"]!.GetValue<string>(), request.Workspace,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        var now = DateTimeOffset.UtcNow.ToString("O");
        if (existing.Key is not null)
        {
            existing.Value!["sessionIds"]!.AsArray().Insert(0, JsonValue.Create(request.NativeId));
            existing.Value["updatedAt"] = now;
        }
        else
        {
            var id = Guid.NewGuid().ToString();
            records[id] = JsonSerializer.SerializeToNode(new { path = request.Workspace, title = Path.GetFileName(request.Workspace),
                sessionIds = new[] { request.NativeId }, createdAt = now, updatedAt = now });
            _value["global"]!["workspaceIds"]!.AsArray().Insert(0, JsonValue.Create(id));
        }
        return JsonSerializer.SerializeToUtf8Bytes(_value, new JsonSerializerOptions { WriteIndented = true });
    }
    public void Publish(byte[] bytes)
    {
        SnapshotFiles.AssertLocalFile(_path);
        if (_before is null ? File.Exists(_path) : !File.Exists(_path) || new FileInfo(_path).Length != _before.Length || !File.ReadAllBytes(_path).AsSpan().SequenceEqual(_before))
            throw new IOException("dsh 工作区在导入时变化，请退出 dsh 后重试。");
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".arb-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { file.Write(bytes); file.Flush(true); }
            File.Move(temp, _path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public static HashSet<string> Archived(string root, List<ReadNotice> notices)
    {
        try
        {
            var workspace = new DshWorkspace(root);
            return workspace._value["global"]!["archivedSessionIds"]?.AsArray().Select(id => id!.GetValue<string>()).ToHashSet() ?? [];
        }
        catch (Exception ex) when (DshStore.IsReadError(ex))
        { notices.Add(new("index_unreadable", "dsh 工作区索引不可读，归档状态可能不完整。")); return []; }
    }
}
