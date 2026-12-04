using System.Security.Cryptography;

namespace AgentRecordBridge.Packaging;

public static class PackageFiles
{
    public const long MaximumBlobBytes = 1024L * 1024 * 1024;
    public const long MaximumTotalBytes = 4L * 1024 * 1024 * 1024;
    public static void AssertLocalPath(string path)
    {
        path = Path.GetFullPath(path);
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            throw new IOException("请选择本地目录或本地文件。");
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
            if (File.Exists(current) || Directory.Exists(current))
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("路径包含符号链接或目录联接：" + current);
    }
    public static string HashFile(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
    }
    public static async Task CopyAsync(Stream input, Stream output, long maximum, CancellationToken token)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            total += read;
            if (total > maximum) throw new InvalidDataException("文件超过大小上限。");
            await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
        }
    }
    public static string SafeName(string value)
    {
        var name = value.Replace('\\', '/').Split('/').LastOrDefault() ?? "file";
        name = new string(name.Normalize().Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' || c is >= '\u4e00' and <= '\u9fff' ? c : '_').ToArray()).Trim('.', ' ');
        if (name.Length > 100) name = name[..100];
        return string.IsNullOrWhiteSpace(name) ? "file" : name;
    }
}

/// <summary>Owns only a fresh, randomly named directory created by this instance.</summary>
public sealed class TransferStaging : IDisposable
{
    public string Path { get; }
    public TransferStaging()
    {
        var parent = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AgentRecordBridge");
        PackageFiles.AssertLocalPath(parent);
        Directory.CreateDirectory(parent);
        Path = System.IO.Path.Combine(parent, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }
    public void Dispose()
    {
        try { PackageFiles.AssertLocalPath(Path); if (Directory.Exists(Path)) Directory.Delete(Path, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
