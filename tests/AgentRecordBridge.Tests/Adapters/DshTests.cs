using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentRecordBridge.Adapters.Dsh;
using AgentRecordBridge.Domain.Records;
using AgentRecordBridge.Domain.Transfer;
using ZstdSharp;

namespace AgentRecordBridge.Tests.Adapters;

internal sealed class SyntheticDshInstallation(string? version = "synthetic", int? format = 4, bool running = false) : IDshInstallation
{
    public DshInstallationInfo Inspect() => new(version, format, running);
}

public sealed class DshTests
{
    [Theory]
    [InlineData("0.2.2-rc.5")]
    [InlineData("999.1")]
    [InlineData(null)]
    public async Task Compatible_schema_does_not_require_exact_application_version(string? version)
    {
        using var fixture = new Fixture();
        var target = await new DshAdapter(new SyntheticDshInstallation(version)).InspectTargetAsync(fixture.Root, default);
        Assert.True(target.CanImport, target.Description);
        Assert.Equal(NativeHistorySupport.Reasoning | NativeHistorySupport.Tools, target.NativeHistory);
    }

    [Fact]
    public async Task Running_target_and_unknown_format_fail_before_writes()
    {
        using var fixture = new Fixture();
        foreach (var install in new[] { new SyntheticDshInstallation(running: true), new SyntheticDshInstallation(format: 5) })
        {
            var adapter = new DshAdapter(install);
            Assert.False((await adapter.InspectTargetAsync(fixture.Root, default)).CanImport);
            await Assert.ThrowsAsync<IOException>(() => adapter.ImportAsync(fixture.Request(), default));
            Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Root));
        }
    }

    [Fact]
    public async Task Import_preserves_all_kinds_labels_closed_turns_and_existing_registry_fields()
    {
        using var fixture = new Fixture(); var request = fixture.Request();
        var first = await fixture.Adapter.ImportAsync(request, default);
        var registryPath = Path.Combine(fixture.Root, "storages", "workspace.json");
        var registry = JsonNode.Parse(File.ReadAllText(registryPath))!; registry["futureField"] = "preserve";
        File.WriteAllText(registryPath, registry.ToJsonString());
        var next = request with { NativeId = Guid.NewGuid().ToString() };
        await fixture.Adapter.ImportAsync(next, default);
        var scan = await fixture.Adapter.ScanAsync(fixture.Root, false, default);
        Assert.Equal(2, scan.Records.Count);
        var preview = await fixture.Adapter.ReadAsync(scan.Records.Single(r => r.Locator.NativeId == request.NativeId).Locator, default);
        Assert.Equal(request.Entries.Select(e => (e.Kind, e.Text)), preview.Entries.Select(e => (e.Kind, e.Text)));
        Assert.Equal("原生工具标题 🌌", preview.Entries.Single(e => e.Kind == RecordEntryKind.Tool).Label);
        Assert.Equal("preserve", JsonNode.Parse(File.ReadAllText(registryPath))!["futureField"]!.GetValue<string>());
        var rows = fixture.Rows(first.RecordPath);
        Assert.Equal(request.Entries.Count, rows.Count(r => r["type"]?.GetValue<string>() == "turn/end"));
        Assert.DoesNotContain(rows, r => r["data"]?["message"]?["isError"] is not null);
        var before = File.ReadAllBytes(first.RecordPath);
        await Assert.ThrowsAsync<IOException>(() => fixture.Adapter.ImportAsync(request, default));
        Assert.Equal(before, File.ReadAllBytes(first.RecordPath));
    }

    [Fact]
    public async Task Scan_keeps_latest_generation_archives_and_filters_children()
    {
        using var fixture = new Fixture();
        for (var i = 0; i < 14; i++) await fixture.Adapter.ImportAsync(fixture.Request(), default);
        var scan = await fixture.Adapter.ScanAsync(fixture.Root, false, default);
        Assert.Equal(14, scan.Records.Count);
        var first = scan.Records[0]; var path = Path.Combine(fixture.Root, first.Locator.RelativePath);
        var rows = fixture.Rows(path); rows[0]["version"] = 3;
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(path)!, "session.v3.jsonl"), string.Join("\n", rows.Select(r => r.ToJsonString())));
        Assert.Equal(14, (await fixture.Adapter.ScanAsync(fixture.Root, false, default)).Records.Count);
        var reg = Path.Combine(fixture.Root, "storages", "workspace.json"); var node = JsonNode.Parse(File.ReadAllText(reg))!;
        node["global"]!["archivedSessionIds"]!.AsArray().Add(first.Locator.NativeId); File.WriteAllText(reg, node.ToJsonString());
        Assert.Equal(13, (await fixture.Adapter.ScanAsync(fixture.Root, false, default)).Records.Count);
        Assert.Equal(14, (await fixture.Adapter.ScanAsync(fixture.Root, true, default)).Records.Count);
        var child = scan.Records[1]; var childPath = Path.Combine(fixture.Root, child.Locator.RelativePath);
        var childRows = fixture.Rows(childPath); childRows[0]["origin"] = "subagent"; childRows[0]["delegationDepth"] = 1;
        File.Delete(childPath);
        DshWriter.Save(childPath, Encoding.UTF8.GetBytes(string.Join("\n", childRows.Select(r => r.ToJsonString())) + "\n"), true);
        Assert.Equal(12, (await fixture.Adapter.ScanAsync(fixture.Root, false, default)).Records.Count);
        Assert.Equal(13, (await fixture.Adapter.ScanAsync(fixture.Root, true, default)).Records.Count);
    }

    [Fact]
    public async Task Full_capture_exceeds_preview_bounds_and_never_modifies_original()
    {
        using var fixture = new Fixture(); var request = fixture.Request();
        request = request with { Entries = Enumerable.Range(0, 2100).Select(i => new RecordEntry("u" + i, RecordEntryKind.User, null, "用户",
            i == 2099 ? new string('x', 25000) + "TAIL" : "message " + i, i)).ToArray() };
        var result = await fixture.Adapter.ImportAsync(request, default);
        var record = Assert.Single((await fixture.Adapter.ScanAsync(fixture.Root, false, default)).Records);
        var before = File.ReadAllBytes(result.RecordPath);
        var preview = await fixture.Adapter.ReadAsync(record.Locator, default); Assert.True(preview.IsPartial); Assert.Equal(2000, preview.Entries.Count);
        var capture = await fixture.Adapter.CaptureAsync(record, Path.Combine(fixture.Root, "stage"), default);
        Assert.Equal(2100, capture.Entries.Count); Assert.EndsWith("TAIL", capture.Entries[^1].Text);
        Assert.Equal(before, File.ReadAllBytes(result.RecordPath));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \r\n\t ")]
    public async Task Empty_reasoning_is_not_display_history_but_original_log_is_preserved(string empty)
    {
        using var fixture = new Fixture(); var request = fixture.Request();
        var entries = request.Entries.ToList();
        entries.Insert(entries.Count - 1, new("empty-reasoning", RecordEntryKind.Reasoning, null, "思考摘要", empty, 99));
        var path = Path.Combine(fixture.Root, "sessions", "synthetic", request.NativeId, "session.v4.jsonl.zstd");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Native dsh can settle an empty reasoning block immediately before the final answer.
        DshWriter.Save(path, DshWriter.Write(request with { Entries = entries }), compressed: true);
        var before = File.ReadAllBytes(path);
        var record = Assert.Single((await fixture.Adapter.ScanAsync(fixture.Root, false, default)).Records);
        var preview = await fixture.Adapter.ReadAsync(record.Locator, default);
        var capture = await fixture.Adapter.CaptureAsync(record, Path.Combine(fixture.Root, "stage"), default);
        Assert.Equal(request.Entries.Select(e => (e.Kind, e.Text)), preview.Entries.Select(e => (e.Kind, e.Text)));
        Assert.Equal(request.Entries.Select(e => (e.Kind, e.Text)), capture.Entries.Select(e => (e.Kind, e.Text)));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(before, File.ReadAllBytes(Assert.Single(capture.Sources).SnapshotPath));
    }

    [Theory]
    [InlineData("unknown/required")]
    [InlineData("invalid-sequence")]
    [InlineData("torn-tail")]
    public async Task Incomplete_or_required_unknown_events_cannot_be_exported(string damage)
    {
        using var fixture = new Fixture(); var result = await fixture.Adapter.ImportAsync(fixture.Request(), default);
        var rows = fixture.Rows(result.RecordPath); var plain = Path.Combine(Path.GetDirectoryName(result.RecordPath)!, "session.v4.jsonl");
        File.Delete(result.RecordPath);
        if (damage == "torn-tail") File.WriteAllText(plain, string.Join("\n", rows.Select(r => r.ToJsonString())) + "\n{broken");
        else
        {
            rows.Add(JsonSerializer.SerializeToNode(new { type = damage, seq = damage == "invalid-sequence" ? 999 : rows.Count - 1, time = 1, data = new { } })!);
            File.WriteAllText(plain, string.Join("\n", rows.Select(r => r.ToJsonString())));
        }
        var record = Assert.Single((await fixture.Adapter.ScanAsync(fixture.Root, false, default)).Records);
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Adapter.CaptureAsync(record, Path.Combine(fixture.Root, "stage"), default));
    }

    [Fact]
    public async Task Attachment_hashes_resolve_only_inside_the_selected_home_and_capture_bytes()
    {
        using var fixture = new Fixture(); var result = await fixture.Adapter.ImportAsync(fixture.Request(), default);
        var rows = fixture.Rows(result.RecordPath); var user = rows.First(r => r["type"]?.GetValue<string>() == "user/message");
        var hash = new string('a', 64);
        user["data"]!["content"]!.AsArray().Add(JsonSerializer.SerializeToNode(new { type = "file", attachment = new { attachmentId = "sha256:" + hash, name = "test.txt", bytes = 9 } }));
        var asset = Path.Combine(fixture.Root, "attachments", "v1", "files", "aa", hash, "test.txt"); Directory.CreateDirectory(Path.GetDirectoryName(asset)!); File.WriteAllText(asset, "synthetic");
        using (var compressor = new Compressor()) File.WriteAllBytes(result.RecordPath, compressor.Wrap(Encoding.UTF8.GetBytes(string.Join("\n", rows.Select(r => r.ToJsonString())))).ToArray());
        var record = Assert.Single((await fixture.Adapter.ScanAsync(fixture.Root, false, default)).Records);
        var capture = await fixture.Adapter.CaptureAsync(record, Path.Combine(fixture.Root, "stage"), default);
        Assert.Contains(capture.Files, f => f.LocalPath == asset && f.Availability == FileAvailability.Present);
    }

    [Fact]
    public async Task Failed_attempt_reasoning_remains_separate_and_never_displays_provider_replay_state()
    {
        using var fixture = new Fixture(); var result = await fixture.Adapter.ImportAsync(fixture.Request(), default);
        var rows = fixture.Rows(result.RecordPath);
        rows.Add(JsonSerializer.SerializeToNode(new { type = "assistant/attempt", seq = rows.Count - 1, time = 2,
            data = new { turn = 99, step = 1, replayState = "PRIVATE_REPLAY", stream = new object[] {
                new { type = "chunk", time = 2, chunk = new { type = "reasoning-delta", index = 0, text = "visible attempt reasoning" } },
                new { type = "chunk", time = 2, chunk = new { type = "text-delta", index = 1, text = "uncommitted output" } } } } })!);
        var plain = Path.Combine(fixture.Root, "session.v4.jsonl"); File.WriteAllText(plain, string.Join("\n", rows.Select(r => r.ToJsonString())));
        var log = DshHistory.Read(plain, default, full: true);
        Assert.Contains(log.Preview.Entries, e => e.Kind == RecordEntryKind.Reasoning && e.Text == "visible attempt reasoning");
        Assert.Contains(log.Preview.Entries, e => e.Kind == RecordEntryKind.Tool && e.Text == "uncommitted output");
        Assert.DoesNotContain(log.Preview.Entries, e => e.Text.Contains("PRIVATE_REPLAY"));
    }

    [Fact]
    public void Legacy_packed_deltas_are_merged_once_without_becoming_duplicate_replies()
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root, "session.jsonl");
        File.WriteAllText(path, """
            {"type":"session","version":0,"id":"synthetic","createdAt":1}
            {"type":"reasoning-chunks","seq0":0,"time0":1,"data":{"turn":1,"step":1,"index":0,"dt":[1,1],"texts":["a","b","c"]}}
            {"type":"text-chunks","seq0":3,"time0":4,"data":{"turn":1,"step":1,"index":1,"dt":[1,1],"texts":["d","e","f"]}}
            """);
        var log = DshHistory.Read(path, default, full: true);
        Assert.Equal(new[] { (RecordEntryKind.Reasoning, "abc"), (RecordEntryKind.Assistant, "def") }, log.Preview.Entries.Select(e => (e.Kind, e.Text)));
        File.AppendAllText(path, "\n" + JsonSerializer.Serialize(new { type = "assistant/message", seq = 6, time = 7, data = new { turn = 1, step = 1,
            message = new { content = new[] { new { type = "reasoning", text = "abc" }, new { type = "text", text = "def" } } } } }));
        Assert.Equal(2, DshHistory.Read(path, default, full: true).Preview.Entries.Count);
    }

    [Fact]
    public void Reused_tool_ids_in_later_turns_do_not_overwrite_earlier_history()
    {
        using var fixture = new Fixture(); var request = fixture.Request();
        request = request with { Entries = new[] { request.Entries[2], request.Entries[2] with { Text = "second result" } } };
        var rows = Encoding.UTF8.GetString(DshWriter.Write(request)).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => JsonNode.Parse(s)!).ToList();
        foreach (var row in rows)
        {
            var type = row["type"]?.GetValue<string>();
            if (type == "assistant/message") row["data"]!["message"]!["content"]![0]!["id"] = "same-call";
            if (type == "tool/call") row["data"]!["callId"] = "same-call";
            if (type == "tool/result") { row["data"]!["message"]!["toolCallId"] = "same-call"; row["data"]!["message"]!["source"]!["callId"] = "same-call"; }
        }
        var path = Path.Combine(fixture.Root, "session.v4.jsonl"); File.WriteAllText(path, string.Join("\n", rows.Select(r => r.ToJsonString())));
        Assert.Equal(request.Entries.Select(e => e.Text), DshHistory.Read(path, default, full: true).Preview.Entries.Select(e => e.Text));
    }

    [Fact]
    public async Task Unsupported_new_generation_never_falls_back_to_stale_history()
    {
        using var fixture = new Fixture(); var result = await fixture.Adapter.ImportAsync(fixture.Request(), default);
        var rows = fixture.Rows(result.RecordPath); rows[0]["version"] = 5;
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(result.RecordPath)!, "session.v5.jsonl"), rows[0].ToJsonString());
        var scan = await fixture.Adapter.ScanAsync(fixture.Root, false, default);
        Assert.Empty(scan.Records); Assert.Contains(scan.Notices, n => n.Code == "record_unreadable");
        Assert.False((await fixture.Adapter.InspectTargetAsync(fixture.Root, default)).CanImport);
    }

    [Fact]
    public void Stale_registry_cannot_overwrite_external_edits()
    {
        using var fixture = new Fixture();
        var registry = new DshWorkspace(fixture.Root); var bytes = registry.Register(fixture.Request());
        Directory.CreateDirectory(Path.Combine(fixture.Root, "storages")); var path = Path.Combine(fixture.Root, "storages", "workspace.json");
        File.WriteAllText(path, "external change");
        Assert.Throws<IOException>(() => registry.Publish(bytes)); Assert.Equal("external change", File.ReadAllText(path));
    }

    [Fact]
    public async Task Traversal_and_cancellation_fail_without_writes()
    {
        using var fixture = new Fixture();
        await Assert.ThrowsAsync<IOException>(() => fixture.Adapter.ReadAsync(new("dsh", fixture.Root, "../session.v4.jsonl", "id"), default));
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Adapter.ImportAsync(fixture.Request(), cancel.Token));
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Root));
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "AgentRecordBridge.Tests", Guid.NewGuid().ToString("N"));
        public DshAdapter Adapter { get; } = new(new SyntheticDshInstallation());
        public Fixture() => Directory.CreateDirectory(Root);
        public NativeImportRequest Request()
        {
            var entries = new[] { new RecordEntry("u", RecordEntryKind.User, null, "用户", "synthetic question", 1),
                new("r", RecordEntryKind.Reasoning, null, "思考摘要", "synthetic reasoning summary", 2),
                new("t", RecordEntryKind.Tool, null, "原生工具标题 🌌", "SHOULD_NOT_EXECUTE\nunknown result", 3),
                new("c", RecordEntryKind.Compaction, null, "摘要", "compaction", 4),
                new("a", RecordEntryKind.Assistant, null, "助手", "synthetic answer", 5) };
            var packed = new PackedRecord("source", "dsh", "old", "合成标题 🌌", Root, "synthetic", null, DateTimeOffset.UtcNow, entries, [], [], []);
            return new(Guid.NewGuid().ToString(), Root, Root, packed.Title, packed, entries);
        }
        public List<JsonNode> Rows(string path)
        {
            var bytes = File.ReadAllBytes(path); if (path.EndsWith(".zstd"))
            { using var input = new MemoryStream(bytes); using var decoder = new DecompressionStream(input); using var output = new MemoryStream(); decoder.CopyTo(output); bytes = output.ToArray(); }
            return Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => JsonNode.Parse(s)!).ToList();
        }
        public void Dispose() => Directory.Delete(Root, true);
    }
}
