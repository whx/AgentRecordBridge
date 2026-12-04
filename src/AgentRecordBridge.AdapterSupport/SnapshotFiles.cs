using System.Security.Cryptography;
using System.Text;
using ZstdSharp;
using ZstdSharp.Unsafe;

namespace AgentRecordBridge.AdapterSupport;

internal static class SnapshotFiles
{
    internal const long MaximumBytes = 256L * 1024 * 1024;

    public static void AssertLocalFile(string path)
    {
        path = Path.GetFullPath(path);
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            throw new IOException("不自动访问网络路径。");
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
            if (File.Exists(current) || Directory.Exists(current))
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("不跟随符号链接或目录联接：" + current);
    }

    public static string Copy(string source, string destination, CancellationToken token, long maximum = MaximumBytes)
    {
        AssertLocalFile(source);
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var length = input.Length;
        if (length > maximum) throw new IOException("文件超过导出大小上限：" + source);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            CopyBytes(input, output, length, token);
        // Re-read the same handle: reject a source changed in place or appended during capture.
        input.Position = 0;
        using var captured = File.OpenRead(destination);
        if (input.Length != length || !SHA256.HashData(input).AsSpan().SequenceEqual(SHA256.HashData(captured)) || input.Length != length)
            throw new IOException("记录在导出期间发生变化，请在该会话停止写入后重试。");
        token.ThrowIfCancellationRequested();
        return destination;
    }

    public static void CopyBytes(Stream input, Stream output, long length, CancellationToken token)
    {
        var buffer = new byte[81920];
        while (length > 0)
        {
            token.ThrowIfCancellationRequested();
            var count = input.Read(buffer, 0, (int)Math.Min(buffer.Length, length));
            if (count == 0) throw new EndOfStreamException("文件在读取期间被截断。");
            output.Write(buffer, 0, count);
            length -= count;
        }
    }

    public static string Decode(string source, string destination, CancellationToken token, long? prefix = null)
    {
        using var file = File.OpenRead(source);
        using Stream input = source.EndsWith(".zst", StringComparison.OrdinalIgnoreCase) ? new DecompressionStream(file) : file;
        if (input is DecompressionStream decoder) decoder.SetParameter(ZSTD_dParameter.ZSTD_d_windowLogMax, 27);
        using var output = new FileStream(destination, FileMode.CreateNew);
        var remaining = prefix ?? MaximumBytes;
        var buffer = new byte[81920];
        while (remaining > 0)
        {
            token.ThrowIfCancellationRequested();
            var count = input.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length));
            if (count == 0) { if (prefix.HasValue) throw new InvalidDataException("历史片段长度不足。"); return destination; }
            output.Write(buffer, 0, count);
            remaining -= count;
        }
        if (!prefix.HasValue && input.ReadByte() != -1) throw new InvalidDataException("解压后的记录超过 256 MiB 上限。");
        return destination;
    }

    public static void RequireComplete(IEnumerable<AgentRecordBridge.Domain.Records.ReadNotice> notices)
    {
        var problem = notices.FirstOrDefault(n => n.Code is "invalid_lines" or "preview_limit" or "entry_limit" or
            "file_reference_limit" or "source_changed" or "compressed_read_error" or "file_index_unreadable" or "file_index_unsupported" or "history_base_not_expanded");
        if (problem is not null) throw new InvalidDataException("无法完整导出：" + problem.Message);
    }
}
