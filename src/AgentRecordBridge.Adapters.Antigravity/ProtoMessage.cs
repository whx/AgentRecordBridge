using System.Text;

namespace AgentRecordBridge.Adapters.Antigravity;

/// <summary>Bounded wire reader for storage headers and the small native history projection.
/// Unknown fields stay in source snapshots; no generated vendor code or executable schema is loaded.</summary>
internal sealed class ProtoMessage
{
    internal sealed record Field(int Number, int WireType, ulong Integer, ReadOnlyMemory<byte> Bytes);
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    public IReadOnlyList<Field> Fields { get; }
    private ProtoMessage(IReadOnlyList<Field> fields) => Fields = fields;

    public static ProtoMessage Read(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length > 256 * 1024 * 1024) throw new InvalidDataException("Antigravity 消息超过大小上限。");
        var fields = new List<Field>();
        var position = 0;
        while (position < bytes.Length)
        {
            if (fields.Count >= 1_000_000) throw new InvalidDataException("Antigravity 消息字段过多。");
            var tag = Varint(bytes.Span, ref position);
            var number = checked((int)(tag >> 3));
            if (number is <= 0 or > 536870911) throw new InvalidDataException("无效的 Protobuf 字段。");
            var wire = (int)(tag & 7);
            if (wire == 0) { fields.Add(new(number, wire, Varint(bytes.Span, ref position), default)); continue; }
            var length = wire switch { 1 => 8, 5 => 4, 2 => checked((int)Varint(bytes.Span, ref position)),
                _ => throw new InvalidDataException("不支持的 Protobuf 编码。") };
            if (length > bytes.Length - position) throw new InvalidDataException("Antigravity 消息被截断。");
            fields.Add(new(number, wire, 0, bytes.Slice(position, length)));
            position += length;
        }
        return new(fields);
    }

    public string Text(int number) => Utf8.GetString(Data(number).Span);
    public ulong Number(int number) => Fields.LastOrDefault(f => f.Number == number && f.WireType == 0)?.Integer ?? 0;
    public ReadOnlyMemory<byte> Data(int number) => Fields.LastOrDefault(f => f.Number == number && f.WireType == 2)?.Bytes ?? default;
    public ProtoMessage Message(int number) => Read(Data(number));
    public IEnumerable<ProtoMessage> Messages(int number) => Fields.Where(f => f.Number == number && f.WireType == 2).Select(f => Read(f.Bytes));
    public DateTimeOffset? Timestamp(int number)
    {
        if (Data(number).IsEmpty) return null;
        var message = Message(number);
        try { return DateTimeOffset.FromUnixTimeSeconds(checked((long)message.Number(1))).AddTicks(checked((long)message.Number(2) / 100)); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    private static ulong Varint(ReadOnlySpan<byte> bytes, ref int position)
    {
        ulong result = 0;
        for (var shift = 0; shift < 70; shift += 7)
        {
            if (position >= bytes.Length) throw new InvalidDataException("Protobuf 整数被截断。");
            var b = bytes[position++];
            if (shift == 63 && b > 1) throw new InvalidDataException("Protobuf 整数溢出。");
            result |= (ulong)(b & 127) << shift;
            if (b < 128) return result;
        }
        throw new InvalidDataException("Protobuf 整数溢出。");
    }

    public static byte[] Write(params (int Number, object Value)[] fields)
    {
        using var stream = new MemoryStream();
        void Integer(ulong value)
        {
            while (value >= 128) { stream.WriteByte((byte)(value | 128)); value >>= 7; }
            stream.WriteByte((byte)value);
        }
        foreach (var (number, value) in fields)
        {
            if (value is ulong integer) { Integer((ulong)number << 3); Integer(integer); }
            else
            {
                var data = value is string text ? Utf8.GetBytes(text) : (byte[])value;
                Integer(((ulong)number << 3) | 2); Integer((ulong)data.Length); stream.Write(data);
            }
        }
        return stream.ToArray();
    }

    public static byte[] Time(DateTimeOffset value) => Write((1, unchecked((ulong)value.ToUnixTimeSeconds())),
        (2, (ulong)((value.UtcTicks % TimeSpan.TicksPerSecond) * 100)));
}
