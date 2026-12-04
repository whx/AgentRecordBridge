namespace AgentRecordBridge.AdapterSupport;

internal static class StorePaths
{
    public static string NormalizeRoot(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("未找到数据目录。");
        root = root.Trim();
        if (root == "~" || root.StartsWith("~/", StringComparison.Ordinal) || root.StartsWith("~\\", StringComparison.Ordinal))
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), root.Length > 1 ? root[2..] : "");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    }

    public static void RejectLinks(string root, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(root, path, comparison) && !path.StartsWith(root + Path.DirectorySeparatorChar, comparison))
            throw new IOException("路径不在数据目录内。");
        for (var current = path; ; current = Path.GetDirectoryName(current)!)
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("暂不跟随符号链接或目录联接。");
            if (string.Equals(current, root, comparison)) break;
            if (Path.GetDirectoryName(current) is null) throw new IOException("路径不在数据目录内。");
        }
    }

    public static bool IsSafeId(string id) => id.Length is > 0 and <= 128 &&
        id.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
}
