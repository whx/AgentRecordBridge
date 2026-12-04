using System.Text;
using System.Text.Json;
using AgentRecordBridge.Domain.Records;
using AgentRecordBridge.Domain.Transfer;

namespace AgentRecordBridge.Adapters.Dsh;

internal static class DshWriter
{
    public static void Save(string path, byte[] bytes, bool compressed)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        if (compressed)
        {
            // dsh's listing reads only the first frame, which MUST contain exactly the header line.
            var boundary = Array.IndexOf(bytes, (byte)'\n') + 1;
            if (boundary <= 0) throw new InvalidDataException("dsh 日志缺少完整会话头。");
            using var compressor = new ZstdSharp.Compressor();
            compressor.SetParameter(ZstdSharp.Unsafe.ZSTD_cParameter.ZSTD_c_checksumFlag, 1);
            output.Write(compressor.Wrap(bytes.AsSpan(0, boundary)));
            if (boundary < bytes.Length) output.Write(compressor.Wrap(bytes.AsSpan(boundary)));
        }
        else output.Write(bytes);
        output.Flush(true);
    }

    public static byte[] Write(NativeImportRequest request)
    {
        using var output = new MemoryStream(); var seq = 0; var turn = 0;
        var time = Math.Max(0, (request.Record.CreatedAt ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds());
        Row(new { type = "session", version = 4, id = request.NativeId, createdAt = time, cwd = request.Workspace, isSeeded = false, delegationDepth = 0 });
        Event("session/title", new { title = request.Title, messageSeqs = Array.Empty<int>(), source = new { kind = "user" } });
        foreach (var entry in request.Entries)
        {
            turn++; time = Math.Max(0, (entry.Timestamp ?? DateTimeOffset.FromUnixTimeMilliseconds(time)).ToUnixTimeMilliseconds());
            Event("turn/start", new { turn });
            if (entry.Kind == RecordEntryKind.User)
                Event("user/message", Message("user", new { kind = "user" }, new[] { new { type = "text", text = entry.Text } }), true);
            else
            {
                Event("step/start", new { turn, step = 1 });
                if (entry.Kind is RecordEntryKind.Assistant or RecordEntryKind.Reasoning)
                    Assistant([new { type = entry.Kind == RecordEntryKind.Reasoning ? "reasoning" : "text", text = entry.Text }]);
                else
                {
                    var callId = "arb-" + Guid.NewGuid().ToString("N"); const string name = "agentrecordbridge_history";
                    var arguments = JsonSerializer.Serialize(new { archiveOnly = true, label = entry.Label });
                    Assistant([new { type = "tool-call", id = callId, name, arguments }]);
                    Event("tool/call", new { turn, step = 1, callId, name, arguments });
                    Event("tool/result", new { turn, step = 1,
                        message = new { id = Guid.NewGuid().ToString(), role = "tool", toolCallId = callId, source = new { kind = "tool", callId },
                            content = new[] { new { type = "text", text = entry.Text } } },
                        meta = new { agentrecordbridge = new { version = 1, label = entry.Label, kind = entry.Kind.ToString() } } }, true);
                }
                Event("step/end", new { turn, step = 1 });
            }
            Event("turn/end", new { turn, reason = new { kind = "completed" } });
        }
        return output.ToArray();
        void Assistant(object[] content) => Event("assistant/message", new { turn, step = 1,
            message = Message("assistant", new { kind = "model", provider = "agentrecordbridge", model = "archive" }, content), stream = Array.Empty<object>() }, true);
        object Message(string role, object source, object content) => new { id = Guid.NewGuid().ToString(), role, source, content };
        void Event(string type, object data, bool surface = false)
        {
            var row = new Dictionary<string, object> { ["type"] = type, ["seq"] = seq++, ["time"] = time, ["data"] = data };
            if (surface) row["surfaceOp"] = "append";
            Row(row);
        }
        void Row(object row)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(row);
            if (output.Length + bytes.Length > 256 * 1024 * 1024) throw new IOException("dsh 导入日志超过 256 MiB。");
            output.Write(bytes); output.WriteByte((byte)'\n');
        }
    }
    public static void Verify(NativeImportRequest request, DshLog read)
    {
        if (read.Id != request.NativeId || read.Workspace != request.Workspace || read.Title != request.Title ||
            !read.Preview.Entries.Select(e => (e.Kind, e.Text)).SequenceEqual(request.Entries.Select(e => (e.Kind, e.Text))) ||
            !read.Preview.Entries.Where(e => e.Kind is RecordEntryKind.Tool or RecordEntryKind.Compaction).Select(e => e.Label)
                .SequenceEqual(request.Entries.Where(e => e.Kind is RecordEntryKind.Tool or RecordEntryKind.Compaction).Select(e => e.Label)))
            throw new InvalidDataException("dsh 导入回读不一致，未注册目标会话。");
    }
}
