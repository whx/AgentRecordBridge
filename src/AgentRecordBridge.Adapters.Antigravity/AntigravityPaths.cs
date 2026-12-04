using AgentRecordBridge.AdapterSupport;

namespace AgentRecordBridge.Adapters.Antigravity;

internal static class AntigravityPaths
{
    public static string DefaultRoot() => Environment.GetEnvironmentVariable("ANTIGRAVITY_DATA_DIR") is { Length: > 0 } path
        ? path : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini");

    public static IReadOnlyList<string> Stores(string path)
    {
        var root = StorePaths.NormalizeRoot(path);
        if (Directory.Exists(Path.Combine(root, "conversations")) || File.Exists(Path.Combine(root, "conversation_summaries.db"))) return [root];
        return new[] { "antigravity", "antigravity-ide" }.Select(name => Path.Combine(root, name)).Where(Directory.Exists).ToArray();
    }

    public static string Target(string path)
    {
        var stores = Stores(path);
        return stores.FirstOrDefault(store => File.Exists(Path.Combine(store, "conversation_summaries.db")))
            ?? throw new IOException("未找到 Antigravity 会话索引。请先打开 Antigravity 并创建一条本地记录；旧版专有索引暂不支持写入。");
    }

    public static string RecordPath(AgentRecordBridge.Domain.Records.RecordLocator locator)
    {
        if (locator.AgentId != "antigravity" || !Guid.TryParseExact(locator.NativeId, "D", out _)) throw new ArgumentException("无效的 Antigravity 会话身份。");
        var relative = locator.RelativePath.Replace('\\', '/');
        if (relative != "conversations/" + locator.NativeId + ".db" && relative != "conversations/" + locator.NativeId + ".pb")
            throw new ArgumentException("会话路径不在 Antigravity conversations 目录内。");
        var root = StorePaths.NormalizeRoot(locator.SourceRoot);
        var path = Path.Combine(root, relative);
        StorePaths.RejectLinks(root, path);
        SnapshotFiles.AssertLocalFile(path);
        return path;
    }
}

internal sealed class AntigravityScratch : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AgentRecordBridge", "antigravity-" + Guid.NewGuid().ToString("N"));
    public AntigravityScratch() => Directory.CreateDirectory(Path);
    public void Dispose()
    {
        try { Directory.Delete(Path, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
