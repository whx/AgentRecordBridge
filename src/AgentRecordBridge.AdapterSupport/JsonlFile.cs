using System.Text;
using System.Text.Json;
using ZstdSharp;
using ZstdSharp.Unsafe;

namespace AgentRecordBridge.AdapterSupport;

/// <summary>Reads a bounded prefix of the file as it existed on open, without blocking its writer.</summary>
internal sealed class JsonlFile : IDisposable
{
    internal const long MaxSnapshotBytes = 64L * 1024 * 1024;
    internal const int MaxLineCharacters = 2 * 1024 * 1024;
    private readonly FileStream _file;
    private readonly StreamReader _reader;
    private readonly PrefixStream _decoded;
    private readonly bool _physicalLimit;
    private readonly int _maximumLineCharacters;
    public long OriginalLength { get; }
    public bool IsLimited => _physicalLimit || _decoded.LimitReached;
    public bool DecodeFailed { get; private set; }
    public bool HasChanged => _file.Length != OriginalLength;

    public JsonlFile(string path, long maximumBytes = MaxSnapshotBytes, CancellationToken token = default, int maximumLineCharacters = MaxLineCharacters)
    {
        _maximumLineCharacters = maximumLineCharacters;
        _file = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 16 * 1024, FileOptions.SequentialScan);
        OriginalLength = _file.Length;
        Stream? pipeline = null;
        try
        {
            // Bound both compressed input and expanded output, and never write a decompressed sibling.
            var compressed = path.EndsWith(".jsonl.zst", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".jsonl.zstd", StringComparison.OrdinalIgnoreCase);
            var physicalBound = compressed ? MaxSnapshotBytes : maximumBytes;
            _physicalLimit = OriginalLength > physicalBound;
            pipeline = new PrefixStream(_file, Math.Min(OriginalLength, physicalBound), false, token);
            if (compressed)
            {
                var decoder = new DecompressionStream(pipeline, leaveOpen: false);
                pipeline = decoder;
                decoder.SetParameter(ZSTD_dParameter.ZSTD_d_windowLogMax, 27); // At most a 128 MiB decoding window.
            }
            _decoded = new PrefixStream(pipeline, maximumBytes, compressed, token);
            pipeline = _decoded;
            _reader = new StreamReader(pipeline, Encoding.UTF8, true, 16 * 1024);
        }
        catch { pipeline?.Dispose(); _file.Dispose(); throw; }
    }

    public IEnumerable<JsonlLine> Lines(CancellationToken token)
    {
        var buffer = new char[8192];
        var line = new StringBuilder();
        var number = 1;
        var oversized = false;
        int count;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { count = _reader.Read(buffer, 0, buffer.Length); }
            catch (Exception ex) when (ex is ZstdException or EndOfStreamException or InvalidDataException)
            { DecodeFailed = true; break; }
            if (count == 0) break;
            for (var i = 0; i < count; i++)
            {
                var character = buffer[i];
                if (character == '\n')
                {
                    yield return new JsonlLine(number++, oversized ? null : line.ToString().TrimEnd('\r'), oversized);
                    line.Clear();
                    oversized = false;
                }
                else if (!oversized)
                {
                    if (line.Length < _maximumLineCharacters) line.Append(character);
                    else { oversized = true; line.Clear(); }
                }
            }
        }
        // A valid final record without LF is accepted; an unfinished JSON value is reported by the parser.
        if (line.Length > 0 || oversized)
            yield return new JsonlLine(number, oversized ? null : line.ToString().TrimEnd('\r'), oversized);
    }

    public void Dispose() { _reader.Dispose(); _file.Dispose(); }

    private sealed class PrefixStream(Stream inner, long remaining, bool detectLimit, CancellationToken token) : Stream
    {
        private bool _checkedLimit;
        public bool LimitReached { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            token.ThrowIfCancellationRequested();
            if (count == 0) return 0;
            if (remaining == 0)
            {
                if (detectLimit && !_checkedLimit)
                {
                    _checkedLimit = true;
                    LimitReached = inner.ReadByte() != -1;
                }
                return 0;
            }
            var read = inner.Read(buffer, offset, (int)Math.Min(count, remaining));
            remaining -= read;
            return read;
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}

internal sealed record JsonlLine(int Number, string? Text, bool Oversized);

internal static class JsonFields
{
    public static JsonElement Field(this JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) ? field : default;
    public static string String(this JsonElement value, string name) =>
        value.Field(name).ValueKind == JsonValueKind.String ? value.Field(name).GetString() ?? "" : "";
    public static DateTimeOffset? Time(this JsonElement value, string name)
    {
        var field = value.Field(name);
        if (field.ValueKind == JsonValueKind.Number && field.TryGetInt64(out var milliseconds))
        {
            try { return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds); }
            catch (ArgumentOutOfRangeException) { return null; }
        }
        return DateTimeOffset.TryParse(value.String(name), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var time) ? time : null;
    }
    public static IEnumerable<JsonElement> Items(this JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
}
