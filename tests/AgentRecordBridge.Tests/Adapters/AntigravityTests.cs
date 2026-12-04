using System.Text.Json;
using AgentRecordBridge.Adapters.Antigravity;
using AgentRecordBridge.Domain.Records;
using Microsoft.Data.Sqlite;

namespace AgentRecordBridge.Tests.Adapters;

public sealed class AntigravityTests
{
    [Fact]
    public async Task Import_updates_both_indexes_and_preserves_unknown_summary_cache_fields()
    {
        using var fixture = new Fixture(); SyntheticAntigravity.CreateIndex(fixture.Root);
        var existing = Guid.NewGuid().ToString();
        var before = ProtoMessage.Write((1, ProtoMessage.Write((1, existing), (2, ProtoMessage.Write((1, "original title"))))), (99, "future cache field"));
        var path = Path.Combine(fixture.Root, "agyhub_summaries_proto.pb"); File.WriteAllBytes(path, before);
        var request = SyntheticAntigravity.Request(fixture.Root);
        await fixture.Adapter.ImportAsync(request, default);
        var after = File.ReadAllBytes(path);
        Assert.True(after.AsSpan(0, before.Length).SequenceEqual(before));
        var cache = ProtoMessage.Read(after);
        Assert.Equal("future cache field", cache.Text(99));
        var newSummary = Assert.Single(cache.Messages(1), e => e.Text(1) == request.NativeId);
        Assert.Equal(request.Title, AntigravityStore.FromSummary(newSummary.Data(2)).Title);
        Assert.Single(cache.Messages(1), e => e.Text(1) == existing);
    }

    [Fact]
    public void Summary_cache_detects_concurrent_changes_and_only_rolls_back_its_own_write()
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root, "agyhub_summaries_proto.pb"); var original = ProtoMessage.Write((99, "untouched"));
        File.WriteAllBytes(path, original);
        var cache = new AntigravitySummaryCache(fixture.Root, Guid.NewGuid().ToString(), ProtoMessage.Write((1, "new")));
        cache.Publish(); cache.Rollback(); Assert.Equal(original, File.ReadAllBytes(path));
        var stale = new AntigravitySummaryCache(fixture.Root, Guid.NewGuid().ToString(), ProtoMessage.Write((1, "new")));
        var changed = ProtoMessage.Write((99, "external change")); File.WriteAllBytes(path, changed);
        Assert.Throws<IOException>(() => stale.Publish()); Assert.Equal(changed, File.ReadAllBytes(path));
    }

    [Fact]
    public void Native_projection_keeps_reasoning_tools_attachments_and_unknown_steps_separate()
    {
        using var fixture = new Fixture();
        var history = History("""
            [
              {"type":"CORTEX_STEP_TYPE_USER_INPUT","userInput":{"items":[{"text":"question"}],"media":[{"mimeType":"image/png","inlineData":"AQIDBA=="}]}},
              {"type":"CORTEX_STEP_TYPE_PLANNER_RESPONSE","plannerResponse":{"thinking":"display summary","rawThinking":"DO_NOT_DISPLAY","thinkingSignature":"DO_NOT_DISPLAY","response":"answer"}},
              {"type":"CORTEX_STEP_TYPE_GENERIC","status":"CORTEX_STEP_STATUS_ERROR","metadata":{"toolCall":{"name":"run_command","argumentsJson":"{\"CommandLine\":\"echo synthetic\"}"}},"generic":{"result":{"result":"exit 1: synthetic failure","stepRenderInfo":{"title":"执行命令","markdown":"failure details"}}}},
              {"type":"CORTEX_STEP_TYPE_FUTURE_TOOL","status":"CORTEX_STEP_STATUS_DONE","futureTool":{"result":"future output"}}
            ]
            """);
        var projected = AntigravityHistory.Project(history, fixture.Root, fixture.Root, 20, true);
        Assert.Equal(new[] { RecordEntryKind.User, RecordEntryKind.Reasoning, RecordEntryKind.Assistant, RecordEntryKind.Tool, RecordEntryKind.Tool }, projected.Entries.Select(e => e.Kind));
        Assert.DoesNotContain(projected.Entries, e => e.Text.Contains("DO_NOT_DISPLAY"));
        Assert.Contains("synthetic failure", projected.Entries[3].Text);
        Assert.Contains("echo synthetic", projected.Entries[3].Text);
        Assert.Contains("future output", projected.Entries[4].Text);
        var attachment = Assert.Single(projected.Files);
        Assert.Equal(FileAvailability.Present, attachment.Availability);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(attachment.LocalPath!));
    }

    [Fact]
    public void Preview_truncation_does_not_truncate_capture_and_unexpanded_parents_fail_capture()
    {
        using var fixture = new Fixture();
        var text = new string('x', 21000) + "TAIL";
        var history = History(JsonSerializer.Serialize(new[] { new { type = "CORTEX_STEP_TYPE_PLANNER_RESPONSE", plannerResponse = new { thinking = text } } }));
        var preview = AntigravityHistory.Project(history, fixture.Root, null, 1, false);
        Assert.True(preview.IsPartial);
        Assert.DoesNotContain("TAIL", Assert.Single(preview.Entries).Text);
        Assert.Equal(text, Assert.Single(AntigravityHistory.Project(history, fixture.Root, null, 1, true).Entries).Text);
        Assert.Throws<InvalidDataException>(() => AntigravityHistory.Project(history with { HasParentReferences = true }, fixture.Root, null, 1, true));
    }

    [Fact]
    public async Task Automatic_parent_scan_includes_both_stores_more_than_ten_records_and_brain_artifacts()
    {
        using var fixture = new Fixture();
        foreach (var name in new[] { "antigravity", "antigravity-ide" })
        {
            var root = Path.Combine(fixture.Root, name); SyntheticAntigravity.CreateIndex(root);
            for (var i = 0; i < 7; i++) await fixture.Adapter.ImportAsync(SyntheticAntigravity.Request(root), default);
        }
        var scanned = await fixture.Adapter.ScanAsync(fixture.Root, false, default);
        Assert.Equal(14, scanned.Records.Count);
        var first = scanned.Records[0];
        var artifact = Path.Combine(first.Locator.SourceRoot, "brain", first.Locator.NativeId, "plan.md");
        Directory.CreateDirectory(Path.GetDirectoryName(artifact)!); File.WriteAllText(artifact, "synthetic plan");
        var preview = await fixture.Adapter.ReadAsync(first.Locator, default);
        Assert.Contains(preview.Files, f => f.LocalPath == artifact);
        var capture = await fixture.Adapter.CaptureAsync(first, Path.Combine(fixture.Root, "capture"), default);
        Assert.Contains(capture.Files, f => f.LocalPath == artifact && f.Availability == FileAvailability.Present);
        Assert.Contains(capture.Sources, f => f.Name.EndsWith(".db", StringComparison.Ordinal));
        Assert.DoesNotContain(capture.Sources, f => f.Name == "conversation_summaries.db");
    }

    [Fact]
    public async Task Unknown_version_is_accepted_but_missing_native_capabilities_fail_before_target_writes()
    {
        using var fixture = new Fixture(); SyntheticAntigravity.CreateIndex(fixture.Root);
        var good = await fixture.Adapter.InspectTargetAsync(fixture.Root, default);
        Assert.True(good.CanImport, good.Description); Assert.Contains("999.0.synthetic", good.Description);
        var index = Path.Combine(fixture.Root, "conversation_summaries.db"); var before = File.ReadAllBytes(index);
        fixture.Native.Transform = h => h with { Status = "CASCADE_RUN_STATUS_RUNNING" };
        var bad = await fixture.Adapter.InspectTargetAsync(fixture.Root, default);
        Assert.False(bad.CanImport);
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Adapter.ImportAsync(SyntheticAntigravity.Request(fixture.Root), default));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "conversations")));
        Assert.Equal(before, File.ReadAllBytes(index));
    }

    [Fact]
    public async Task Native_read_errors_and_cancellation_are_not_converted_to_success()
    {
        using var fixture = new Fixture(); SyntheticAntigravity.CreateIndex(fixture.Root);
        fixture.Native.Fail = true;
        Assert.False((await fixture.Adapter.InspectTargetAsync(fixture.Root, default)).CanImport);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Adapter.InspectTargetAsync(fixture.Root, cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Adapter.ImportAsync(SyntheticAntigravity.Request(fixture.Root), cancellation.Token));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "conversations")));
    }

    [Fact]
    public async Task Schema_evolution_accepts_defaulted_columns_but_rejects_unknown_required_columns()
    {
        using var fixture = new Fixture(); SyntheticAntigravity.CreateIndex(fixture.Root);
        using (var db = AntigravityStore.Open(Path.Combine(fixture.Root, "conversation_summaries.db"), true))
        {
            using var command = db.CreateCommand(); command.CommandText = "ALTER TABLE conversation_summaries ADD future TEXT NOT NULL DEFAULT ''"; command.ExecuteNonQuery();
        }
        Assert.True((await fixture.Adapter.InspectTargetAsync(fixture.Root, default)).CanImport);
        using (var db = AntigravityStore.Open(Path.Combine(fixture.Root, "conversation_summaries.db"), true))
        {
            using var command = db.CreateCommand(); command.CommandText = "ALTER TABLE conversation_summaries ADD incompatible TEXT NOT NULL"; command.ExecuteNonQuery();
        }
        Assert.False((await fixture.Adapter.InspectTargetAsync(fixture.Root, default)).CanImport);
    }

    [Fact]
    public async Task Existing_native_identity_is_never_overwritten()
    {
        using var fixture = new Fixture(); SyntheticAntigravity.CreateIndex(fixture.Root);
        var request = SyntheticAntigravity.Request(fixture.Root);
        var result = await fixture.Adapter.ImportAsync(request, default);
        var bytes = File.ReadAllBytes(result.RecordPath);
        await Assert.ThrowsAsync<IOException>(() => fixture.Adapter.ImportAsync(request, default));
        Assert.Equal(bytes, File.ReadAllBytes(result.RecordPath));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "SHOULD_NOT_EXECUTE")));
    }

    [Fact]
    public async Task Reasoning_only_and_tool_only_histories_are_terminal_native_items()
    {
        using var fixture = new Fixture(); SyntheticAntigravity.CreateIndex(fixture.Root);
        foreach (var kind in new[] { RecordEntryKind.Reasoning, RecordEntryKind.Tool })
        {
            var entry = new RecordEntry("one", kind, null, "历史", "synthetic", 1);
            await fixture.Adapter.ImportAsync(SyntheticAntigravity.Request(fixture.Root, [entry]), default);
        }
        var records = (await fixture.Adapter.ScanAsync(fixture.Root, false, default)).Records;
        Assert.Equal(2, records.Count);
        foreach (var record in records) Assert.Single((await fixture.Adapter.ReadAsync(record.Locator, default)).Entries);
    }

    [Fact]
    public void Online_sqlite_snapshot_includes_committed_wal_rows_without_changing_source_bytes()
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root, "live.db");
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()); db.Open();
        using var command = db.CreateCommand(); command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; CREATE TABLE sample(value TEXT); INSERT INTO sample VALUES('committed');"; command.ExecuteNonQuery();
        var dbBefore = SharedBytes(path); var walBefore = SharedBytes(path + "-wal");
        var snapshot = AntigravityStore.Snapshot(path, Path.Combine(fixture.Root, "copy.db"), default);
        using var copied = AntigravityStore.Open(snapshot); using var read = copied.CreateCommand(); read.CommandText = "SELECT value FROM sample";
        Assert.Equal("committed", read.ExecuteScalar());
        Assert.Equal(dbBefore, SharedBytes(path)); Assert.Equal(walBefore, SharedBytes(path + "-wal"));
        static byte[] SharedBytes(string path)
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var bytes = new MemoryStream(); input.CopyTo(bytes); return bytes.ToArray();
        }
    }

    [Theory]
    [InlineData("00")]
    [InlineData("0A10FF")]
    [InlineData("08FFFFFFFFFFFFFFFFFFFF02")]
    public void Malformed_protobuf_headers_are_rejected(string hex) => Assert.Throws<InvalidDataException>(() => ProtoMessage.Read(Convert.FromHexString(hex)));

    [Fact]
    public async Task Traversal_locators_are_rejected_before_native_reader()
    {
        using var fixture = new Fixture();
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Adapter.ReadAsync(new("antigravity", fixture.Root, "../outside.db", Guid.NewGuid().ToString()), default));
        Assert.Equal(0, fixture.Native.Reads);
    }

    private static AntigravityNativeHistory History(string steps) => new(Guid.NewGuid().ToString(), "CASCADE_RUN_STATUS_IDLE", "synthetic",
        JsonSerializer.SerializeToElement(new { }), JsonSerializer.Deserialize<JsonElement[]>(steps)!, []);
    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "AgentRecordBridge.Tests", Guid.NewGuid().ToString("N"));
        public SyntheticAntigravity Native { get; } = new();
        public AntigravityAdapter Adapter { get; }
        public Fixture() { Directory.CreateDirectory(Root); Adapter = new(Native); }
        public void Dispose() => Directory.Delete(Root, true);
    }
}
