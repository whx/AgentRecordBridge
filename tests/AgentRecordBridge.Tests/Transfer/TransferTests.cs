using System.IO.Compression;
using System.Text;
using System.Text.Json;
using AgentRecordBridge.Abstractions.Agents;
using AgentRecordBridge.Abstractions.Records;
using AgentRecordBridge.Adapters.Codex;
using AgentRecordBridge.Adapters.WorkBuddy;
using AgentRecordBridge.Adapters.Antigravity;
using AgentRecordBridge.Adapters.Dsh;
using AgentRecordBridge.Tests.Adapters;
using AgentRecordBridge.Application.Transfer;
using AgentRecordBridge.Domain.Records;
using AgentRecordBridge.Domain.Transfer;
using AgentRecordBridge.Packaging;
using Microsoft.Data.Sqlite;
using ZstdSharp;

namespace AgentRecordBridge.Tests.Transfer;

/// <summary>Every store, database, message and attachment is synthetic and locally generated.</summary>
public sealed class TransferTests
{
    [Theory]
    [InlineData("codex", "workbuddy")]
    [InlineData("workbuddy", "codex")]
    [InlineData("codex", "codex")]
    [InlineData("workbuddy", "workbuddy")]
    [InlineData("antigravity", "codex")]
    [InlineData("antigravity", "workbuddy")]
    [InlineData("codex", "antigravity")]
    [InlineData("workbuddy", "antigravity")]
    [InlineData("antigravity", "antigravity")]
    [InlineData("dsh", "codex")]
    [InlineData("dsh", "workbuddy")]
    [InlineData("dsh", "antigravity")]
    [InlineData("codex", "dsh")]
    [InlineData("workbuddy", "dsh")]
    [InlineData("antigravity", "dsh")]
    [InlineData("dsh", "dsh")]
    public async Task Selected_record_round_trips_with_assets_and_new_identity(string sourceAgent, string targetAgent)
    {
        using var fixture = new Fixture();
        var source = await fixture.Source(sourceAgent);
        var target = fixture.Directory("target");
        if (targetAgent == "workbuddy") fixture.Database(target);
        if (targetAgent == "antigravity") SyntheticAntigravity.CreateIndex(target);
        var originalBytes = File.ReadAllBytes(Path.Combine(source.Locator.SourceRoot, source.Locator.RelativePath));
        using var prepared = await fixture.Service.PrepareAsync([source], null, CancellationToken.None);
        var destination = fixture.Path("export.agentpack");
        var files = prepared.Records.SelectMany(r => r.Files).Where(f => f.Availability == FileAvailability.Present)
            .Select(f => f.LocalPath!).ToHashSet();
        await AgentPackage.WriteAsync(prepared.Records, files, destination, null, CancellationToken.None);
        using var package = await AgentPackage.OpenAsync(destination, CancellationToken.None);
        var packed = Assert.Single(package.Records);
        Assert.Contains(packed.Assets, a => a.Blob is not null);
        Assert.Contains(packed.Assets, a => a.Status == "Missing");
        Assert.Contains(packed.Entries, e => e.Text.Contains("synthetic answer"));
        Assert.Contains(packed.Entries, e => e.Kind == RecordEntryKind.Reasoning && e.Text == "synthetic reasoning summary");
        var restored = fixture.Directory("restored");
        var receipt = Assert.Single(await fixture.Service.ImportAsync(package, targetAgent, target, restored, null, CancellationToken.None));
        Assert.Equal("complete", receipt.State);
        Assert.NotEqual(source.Locator.NativeId, receipt.NativeId);
        Assert.Equal(originalBytes, File.ReadAllBytes(Path.Combine(source.Locator.SourceRoot, source.Locator.RelativePath)));
        var filesRestored = System.IO.Directory.GetFiles(System.IO.Path.Combine(receipt.Workspace, "files"));
        Assert.Contains(filesRestored, f => File.ReadAllText(f) == "synthetic attachment bytes");
        Assert.True(File.Exists(System.IO.Path.Combine(receipt.Workspace, "archive", "record.json")));
        IAgentRecordReader reader = targetAgent switch { "codex" => fixture.Codex, "workbuddy" => fixture.WorkBuddy, "dsh" => fixture.Dsh, _ => fixture.Antigravity };
        var imported = Assert.Single((await reader.ScanAsync(target, false, CancellationToken.None)).Records);
        var preview = await reader.ReadAsync(imported.Locator, CancellationToken.None);
        Assert.Contains(preview.Entries, e => e.Text.Contains("synthetic answer"));
        Assert.Contains(preview.Entries, e => e.Text.Contains(receipt.Workspace));
        {
            var originalTool = Assert.Single(packed.Entries, e => e.Kind == RecordEntryKind.Tool);
            var importedTool = Assert.Single(preview.Entries, e => e.Kind == RecordEntryKind.Tool);
            Assert.Equal(originalTool.Text, importedTool.Text);
            Assert.Equal(originalTool.Label, importedTool.Label);
            Assert.DoesNotContain(preview.Entries, e => e.Kind == RecordEntryKind.Assistant && e.Text.Contains("SHOULD_NOT_EXECUTE"));
            Assert.Contains(preview.Entries, e => e.Kind == RecordEntryKind.Reasoning && e.Text == "synthetic reasoning summary");
            Assert.DoesNotContain(preview.Entries, e => e.Kind == RecordEntryKind.Assistant && e.Text.Contains("synthetic reasoning summary"));
        }
        Assert.False(File.Exists(fixture.Path("SHOULD_NOT_EXECUTE")));
        var again = Assert.Single(await fixture.Service.ImportAsync(package, targetAgent, target, restored, null, CancellationToken.None));
        Assert.Equal(receipt.NativeId, again.NativeId);
        Assert.Contains("跳过", again.Message);
        Assert.Single((await reader.ScanAsync(target, false, CancellationToken.None)).Records);
        using var recaptured = await fixture.Service.PrepareAsync([imported], null, default);
        Assert.Equal(preview.Entries.Where(e => e.Kind is RecordEntryKind.Reasoning or RecordEntryKind.Tool).Select(e => (e.Kind, e.Label, e.Text)),
            recaptured.Records[0].Entries.Where(e => e.Kind is RecordEntryKind.Reasoning or RecordEntryKind.Tool).Select(e => (e.Kind, e.Label, e.Text)));
        if (targetAgent == "workbuddy")
        {
            using var db = Fixture.OpenDb(target);
            using var command = db.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM sessions WHERE id='existing' AND title='existing title'";
            Assert.Equal(1L, command.ExecuteScalar());
        }
    }

    [Fact]
    public async Task Export_reads_beyond_preview_message_and_text_limits()
    {
        using var fixture = new Fixture();
        var source = await fixture.Source("codex");
        var path = System.IO.Path.Combine(source.Locator.SourceRoot, source.Locator.RelativePath);
        var longText = new string('x', 30_000) + "TAIL";
        File.AppendAllText(path, Fixture.CodexRow("response_item", new { type = "message", role = "assistant",
            content = new[] { new { type = "output_text", text = longText } } }));
        for (var i = 0; i < 2500; i++)
            File.AppendAllText(path, Fixture.CodexRow("response_item", new { type = "message", role = "user",
                content = new[] { new { type = "input_text", text = "message " + i } } }));
        using var capture = await fixture.Service.PrepareAsync([source], null, CancellationToken.None);
        Assert.True(capture.Records[0].Entries.Count > 2500);
        Assert.Contains(capture.Records[0].Entries, e => e.Text == longText);
        Assert.Contains(capture.Records[0].Entries, e => e.Text == "message 2499");
    }

    [Fact]
    public async Task History_chain_uses_frozen_parent_prefix_and_never_exports_later_parent_messages()
    {
        using var fixture = new Fixture();
        var root = fixture.Directory("codex");
        var id = Guid.NewGuid().ToString();
        var parentId = Guid.NewGuid().ToString();
        var parent = fixture.Write("codex/sessions/rollout-" + parentId + ".jsonl",
            Fixture.CodexRow("session_meta", new { id, cwd = fixture.Root, history_mode = "paginated", timestamp = "2026-01-01T00:00:00Z" }) +
            Completed("prefix", "frozen parent message"));
        var length = new FileInfo(parent).Length;
        File.AppendAllText(parent, Completed("private", "LATER_PARENT_NOT_SELECTED"));
        // Parent representation is compressed; the boundary is in decoded bytes.
        using (var compressor = new Compressor()) File.WriteAllBytes(parent + ".zst", compressor.Wrap(File.ReadAllBytes(parent)).ToArray());
        File.Delete(parent);
        var head = fixture.Write("codex/sessions/rollout-" + id + ".jsonl",
            Fixture.CodexRow("session_meta", new { id, cwd = fixture.Root, history_mode = "paginated", timestamp = "2026-02-01T00:00:00Z",
                history_base = new { thread_id = parentId, end_ordinal_exclusive = 2, end_byte_offset = length } }) +
            Completed("head", "current message"));
        var record = Assert.Single((await fixture.Codex.ScanAsync(root, false, CancellationToken.None)).Records);
        Assert.Equal(System.IO.Path.GetRelativePath(root, head), record.Locator.RelativePath);
        using var prepared = await fixture.Service.PrepareAsync([record], null, CancellationToken.None);
        var capture = Assert.Single(prepared.Records);
        Assert.Equal(new[] { "frozen parent message", "current message" }, capture.Entries.Select(e => e.Text));
        Assert.All(capture.Sources, source => Assert.DoesNotContain("LATER_PARENT_NOT_SELECTED", File.ReadAllText(source.SnapshotPath)));
        static string Completed(string id, string text) => Fixture.CodexRow("event_msg", new { type = "item_completed",
            turn_id = id, item = new { type = "UserMessage", id, content = new[] { new { type = "text", text } } } });
    }

    [Fact]
    public async Task Missing_history_parent_fails_instead_of_exporting_partial_record()
    {
        using var fixture = new Fixture();
        var root = fixture.Directory("codex");
        var id = Guid.NewGuid().ToString();
        fixture.Write("codex/sessions/rollout-" + id + ".jsonl", Fixture.CodexRow("session_meta", new {
            id, cwd = fixture.Root, history_mode = "paginated", history_base = new {
                thread_id = Guid.NewGuid().ToString(), end_ordinal_exclusive = 1, end_byte_offset = 100 } }));
        var record = Assert.Single((await fixture.Codex.ScanAsync(root, false, CancellationToken.None)).Records);
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Service.PrepareAsync([record], null, CancellationToken.None));
    }

    [Fact]
    public async Task Embedded_attachment_is_extracted_and_packaged()
    {
        using var fixture = new Fixture();
        var source = await fixture.Source("codex");
        File.AppendAllText(System.IO.Path.Combine(source.Locator.SourceRoot, source.Locator.RelativePath),
            Fixture.CodexRow("response_item", new { type = "message", role = "user",
                content = new[] { new { type = "input_image", image_url = "data:image/png;base64,AQIDBA==" } } }));
        using var prepared = await fixture.Service.PrepareAsync([source], null, CancellationToken.None);
        var attachment = Assert.Single(prepared.Records[0].Files, f => f.OriginalPath.StartsWith("内嵌附件 "));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(attachment.LocalPath!));
    }

    [Fact]
    public async Task Missing_selected_asset_leaves_no_partial_destination()
    {
        using var fixture = new Fixture();
        var source = await fixture.Source("codex");
        using var prepared = await fixture.Service.PrepareAsync([source], null, CancellationToken.None);
        var present = prepared.Records.SelectMany(r => r.Files).First(f => f.Availability == FileAvailability.Present);
        File.Delete(present.LocalPath!);
        var destination = fixture.Path("not-written.agentpack");
        await Assert.ThrowsAsync<FileNotFoundException>(() => AgentPackage.WriteAsync(prepared.Records,
            new HashSet<string> { present.LocalPath! }, destination, null, CancellationToken.None));
        Assert.False(File.Exists(destination));
        Assert.Empty(System.IO.Directory.GetFiles(fixture.Root, "*.tmp"));
    }

    [Fact]
    public async Task Excluded_asset_is_explicit_and_absent_from_payloads()
    {
        using var fixture = new Fixture();
        var source = await fixture.Source("workbuddy");
        using var prepared = await fixture.Service.PrepareAsync([source], null, CancellationToken.None);
        var path = fixture.Path("excluded.agentpack");
        await AgentPackage.WriteAsync(prepared.Records, new HashSet<string>(), path, null, CancellationToken.None);
        using var package = await AgentPackage.OpenAsync(path, CancellationToken.None);
        Assert.Contains(package.Records[0].Assets, a => a.Status == "Excluded" && a.Blob is null);
        Assert.All(package.Records[0].Assets, a => Assert.Null(a.Blob));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("/absolute")]
    [InlineData("C:/outside")]
    [InlineData("blobs/../../escape")]
    [InlineData("blobs/CON:stream")]
    public async Task Malicious_archive_paths_are_rejected_without_extraction(string badPath)
    {
        using var fixture = new Fixture();
        var package = fixture.Path("bad.agentpack");
        using (var zip = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open())) writer.Write("{}");
            using (var writer = new StreamWriter(zip.CreateEntry(badPath).Open())) writer.Write("bad");
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => AgentPackage.OpenAsync(package, CancellationToken.None));
        Assert.False(File.Exists(fixture.Path("escape")));
    }

    [Fact]
    public async Task Corrupt_payload_and_duplicate_entry_are_rejected()
    {
        using var fixture = new Fixture();
        var source = await fixture.Source("codex");
        using var preparation = await fixture.Service.PrepareAsync([source], null, CancellationToken.None);
        var path = fixture.Path("valid.agentpack");
        await AgentPackage.WriteAsync(preparation.Records, new HashSet<string>(), path, null, CancellationToken.None);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            var entry = zip.Entries.First(e => e.FullName.StartsWith("blobs/"));
            var name = entry.FullName;
            entry.Delete();
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(Encoding.UTF8.GetBytes("tampered"));
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => AgentPackage.OpenAsync(path, CancellationToken.None));
        var duplicate = fixture.Path("duplicate.agentpack");
        using (var zip = ZipFile.Open(duplicate, ZipArchiveMode.Create))
        {
            zip.CreateEntry("manifest.json");
            zip.CreateEntry("MANIFEST.JSON");
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => AgentPackage.OpenAsync(duplicate, CancellationToken.None));
    }

    [Fact]
    public async Task Cancellation_does_not_publish_a_package()
    {
        using var fixture = new Fixture();
        var source = await fixture.Source("codex");
        using var preparation = await fixture.Service.PrepareAsync([source], null, CancellationToken.None);
        var path = fixture.Path("cancelled.agentpack");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AgentPackage.WriteAsync(preparation.Records,
            new HashSet<string>(), path, null, cancel.Token));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Native_registration_failure_leaves_explicit_receipt_and_prevents_blind_retry()
    {
        using var fixture = new Fixture();
        fixture.Native.Fail = true;
        var source = await fixture.Source("workbuddy");
        using var prep = await fixture.Service.PrepareAsync([source], null, CancellationToken.None);
        var path = fixture.Path("source.agentpack");
        await AgentPackage.WriteAsync(prep.Records, new HashSet<string>(), path, null, CancellationToken.None);
        using var package = await AgentPackage.OpenAsync(path, CancellationToken.None);
        var target = fixture.Directory("target");
        var restore = fixture.Directory("restore");
        await Assert.ThrowsAsync<IOException>(() => fixture.Service.ImportAsync(package, "codex", target, restore, null, CancellationToken.None));
        var receipt = System.IO.Directory.GetFiles(restore, "import-receipt.json", SearchOption.AllDirectories).Single();
        Assert.Contains("needs-review", File.ReadAllText(receipt));
        Assert.Single(fixture.Native.Registered);
        await Assert.ThrowsAsync<IOException>(() => fixture.Service.ImportAsync(package, "codex", target, restore, null, CancellationToken.None));
        Assert.Single(fixture.Native.Registered);
    }

    [Fact]
    public async Task WorkBuddy_rejects_ambiguous_account_and_unknown_schema()
    {
        using var fixture = new Fixture();
        var root = fixture.Directory("target");
        fixture.Database(root);
        using (var db = Fixture.OpenDb(root))
        using (var command = db.CreateCommand())
        {
            command.CommandText = "INSERT INTO sessions(id,cwd,user_id,title,status,created_at,updated_at) VALUES('second','x','other','x','completed',1,1)";
            command.ExecuteNonQuery();
        }
        Assert.False((await fixture.WorkBuddy.InspectTargetAsync(root, CancellationToken.None)).CanImport);
        var empty = fixture.Directory("empty");
        using (var db = Fixture.OpenDb(empty))
        using (var command = db.CreateCommand())
        {
            command.CommandText = "CREATE TABLE sessions(id TEXT,user_id TEXT); INSERT INTO sessions VALUES('one','owner')";
            command.ExecuteNonQuery();
        }
        Assert.False((await fixture.WorkBuddy.InspectTargetAsync(empty, CancellationToken.None)).CanImport);
    }

    [Fact]
    public async Task Missing_Codex_program_and_WorkBuddy_store_do_not_create_target_stores()
    {
        using var fixture = new Fixture();
        var codex = new CodexAdapter(new NativeStub { ExecutableFound = false });
        var target = fixture.Path("uncreated-target");
        Assert.False((await codex.InspectTargetAsync(target, CancellationToken.None)).CanImport);
        var wb = new WorkBuddyAdapter(new WorkBuddyVersionStub("future-version"));
        Assert.False((await wb.InspectTargetAsync(target, CancellationToken.None)).CanImport);
        Assert.False(System.IO.Directory.Exists(target));
    }

    [Theory]
    [InlineData("0.171.0-alpha.13.2", false)]
    [InlineData("0.173.0-alpha.4.1", false)]
    [InlineData("future-version", false)]
    [InlineData("", false)]
    [InlineData("", true)]
    public async Task Codex_uses_native_compatibility_instead_of_exact_version_or_version_readability(string version, bool unreadableVersion)
    {
        using var fixture = new Fixture();
        fixture.Native.Version = version;
        fixture.Native.UnreadableVersion = unreadableVersion;
        var target = fixture.Path("target");
        var inspection = await fixture.Codex.InspectTargetAsync(target, default);
        Assert.True(inspection.CanImport, inspection.Description);
        Assert.Contains("连接检查通过", inspection.Description);
        Assert.False(System.IO.Directory.Exists(target));
        Assert.True(fixture.Native.Checks > 0);
        var source = await fixture.Source("workbuddy");
        using var capture = await fixture.Service.PrepareAsync([source], null, default);
        var path = fixture.Path("source.agentpack");
        await AgentPackage.WriteAsync(capture.Records, new HashSet<string>(), path, null, default);
        using var package = await AgentPackage.OpenAsync(path, default);
        var receipt = Assert.Single(await fixture.Service.ImportAsync(package, "codex", target, fixture.Path("restore"), null, default));
        Assert.Equal("complete", receipt.State);
        Assert.Single(fixture.Native.Registered);
        var record = Assert.Single((await fixture.Codex.ScanAsync(target, false, default)).Records);
        var preview = await fixture.Codex.ReadAsync(record.Locator, default);
        Assert.Single(preview.Entries, e => e.Kind == RecordEntryKind.Tool);
        Assert.Single(preview.Entries, e => e.Kind == RecordEntryKind.Reasoning);
        Assert.Single(preview.Entries, e => e.Kind == RecordEntryKind.Assistant);
    }

    [Fact]
    public async Task Codex_incompatible_native_connection_stops_before_restore_or_target_writes()
    {
        using var fixture = new Fixture();
        fixture.Native.Compatible = false;
        var source = await fixture.Source("workbuddy");
        using var capture = await fixture.Service.PrepareAsync([source], null, default);
        var path = fixture.Path("source.agentpack");
        await AgentPackage.WriteAsync(capture.Records, new HashSet<string>(), path, null, default);
        using var package = await AgentPackage.OpenAsync(path, default);
        var target = fixture.Path("target");
        var restore = fixture.Path("restore");
        var inspection = await fixture.Codex.InspectTargetAsync(target, default);
        Assert.False(inspection.CanImport);
        Assert.Contains("synthetic incompatible protocol", inspection.Description);
        await Assert.ThrowsAsync<IOException>(() => fixture.Service.ImportAsync(package, "codex", target, restore, null, default));
        Assert.False(System.IO.Directory.Exists(target));
        Assert.False(System.IO.Directory.Exists(restore));
        Assert.Empty(fixture.Native.Registered);
    }

    [Fact]
    public async Task Codex_compatibility_cancellation_is_not_treated_as_an_unknown_version()
    {
        using var fixture = new Fixture();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Codex.InspectTargetAsync(fixture.Path("target"), cancel.Token));
        Assert.Equal(0, fixture.Native.Checks);
        Assert.False(System.IO.Directory.Exists(fixture.Path("target")));
    }

    [Theory]
    [InlineData("5.11.3")]
    [InlineData("5.12.0")]
    [InlineData("6.0.0")]
    [InlineData(null)]
    public async Task WorkBuddy_uses_schema_compatibility_instead_of_an_exact_version_gate(string? version)
    {
        using var fixture = new Fixture();
        var wb = new WorkBuddyAdapter(new WorkBuddyVersionStub(version));
        var service = new RecordTransferService([fixture.Codex, wb]);
        var source = await fixture.Source("codex");
        using var capture = await service.PrepareAsync([source], null, default);
        var path = fixture.Path("compatible.agentpack");
        await AgentPackage.WriteAsync(capture.Records, new HashSet<string>(), path, null, default);
        using var package = await AgentPackage.OpenAsync(path, default);
        var target = fixture.Directory("target");
        fixture.Database(target);
        var inspection = await wb.InspectTargetAsync(target, default);
        Assert.True(inspection.CanImport, inspection.Description);
        if (version != "5.11.3") Assert.Contains("按数据结构兼容", inspection.Description);
        var result = Assert.Single(await service.ImportAsync(package, "workbuddy", target, fixture.Directory("restore"), null, default));
        Assert.Equal("complete", result.State);
        Assert.Contains("回读校验", result.Message);
        if (version != "5.11.3") Assert.Contains("按数据结构兼容", result.Message);
        var record = Assert.Single((await wb.ScanAsync(target, false, default)).Records);
        var history = await wb.ReadAsync(record.Locator, default);
        Assert.Single(history.Entries, e => e.Kind == RecordEntryKind.Tool);
        Assert.Single(history.Entries, e => e.Kind == RecordEntryKind.Reasoning);
        Assert.Contains(history.Entries, e => e.Kind == RecordEntryKind.Assistant && e.Text == "synthetic answer");
    }

    [Fact]
    public async Task WorkBuddy_version_detection_failure_is_only_informational()
    {
        using var fixture = new Fixture();
        var target = fixture.Directory("target");
        fixture.Database(target);
        var wb = new WorkBuddyAdapter(new UnreadableWorkBuddyInstallation());
        var inspection = await wb.InspectTargetAsync(target, default);
        Assert.True(inspection.CanImport);
        Assert.Contains("未检测到", inspection.Description);
    }

    [Theory]
    [InlineData("ALTER TABLE sessions ADD COLUMN future_optional TEXT", true)]
    [InlineData("ALTER TABLE sessions ADD COLUMN future_default TEXT NOT NULL DEFAULT 'native-default'", true)]
    [InlineData("ALTER TABLE sessions ADD COLUMN future_generated TEXT GENERATED ALWAYS AS (title) VIRTUAL", true)]
    [InlineData("DELETE FROM sessions; ALTER TABLE sessions ADD COLUMN future_required TEXT NOT NULL; INSERT INTO sessions(id,cwd,user_id,status,created_at,updated_at,future_required) VALUES('existing','x','owner','completed',1,1,'x')", false)]
    [InlineData("ALTER TABLE workspaces ADD COLUMN future_required TEXT NOT NULL", false)]
    [InlineData("ALTER TABLE sessions DROP COLUMN permission_mode", false)]
    [InlineData("CREATE TRIGGER unknown_trigger AFTER INSERT ON sessions BEGIN SELECT 1; END", false)]
    public async Task WorkBuddy_accepts_compatible_schema_extensions_and_rejects_unwritable_layouts(string sql, bool compatible)
    {
        using var fixture = new Fixture();
        var target = fixture.Directory("target");
        fixture.Database(target);
        using (var db = Fixture.OpenDb(target))
        using (var command = db.CreateCommand())
        { command.CommandText = sql; command.ExecuteNonQuery(); }
        var wb = new WorkBuddyAdapter(new WorkBuddyVersionStub("future-version"));
        Assert.Equal(compatible, (await wb.InspectTargetAsync(target, default)).CanImport);
        var source = await fixture.Source("codex");
        using var capture = await fixture.Service.PrepareAsync([source], null, default);
        var path = fixture.Path("source.agentpack");
        await AgentPackage.WriteAsync(capture.Records, new HashSet<string>(), path, null, default);
        using var package = await AgentPackage.OpenAsync(path, default);
        var request = new NativeImportRequest(Guid.NewGuid().ToString(), target, fixture.Directory("workspace"),
            "schema test", package.Records[0], package.Records[0].Entries);
        if (compatible)
            Assert.True(File.Exists((await wb.ImportAsync(request, default)).RecordPath));
        else
        {
            await Assert.ThrowsAsync<IOException>(() => wb.ImportAsync(request, default));
            Assert.False(System.IO.Directory.Exists(System.IO.Path.Combine(target, "projects")));
        }
    }

    [Fact]
    public async Task WorkBuddy_index_readback_failure_rolls_back_only_the_new_history()
    {
        using var fixture = new Fixture();
        var target = fixture.Directory("target");
        fixture.Database(target);
        using (var db = Fixture.OpenDb(target))
        using (var command = db.CreateCommand())
        {
            command.CommandText = "DROP TABLE workspaces; CREATE TABLE workspaces(path TEXT PRIMARY KEY CHECK(path='existing-only'),last_opened_at INTEGER NOT NULL)";
            command.ExecuteNonQuery();
        }
        var source = await fixture.Source("codex");
        using var capture = await fixture.Service.PrepareAsync([source], null, default);
        var path = fixture.Path("source.agentpack");
        await AgentPackage.WriteAsync(capture.Records, new HashSet<string>(), path, null, default);
        using var package = await AgentPackage.OpenAsync(path, default);
        var request = new NativeImportRequest(Guid.NewGuid().ToString(), target, fixture.Directory("workspace"),
            "readback test", package.Records[0], package.Records[0].Entries);
        var error = await Assert.ThrowsAsync<IOException>(() => fixture.WorkBuddy.ImportAsync(request, default));
        Assert.Contains("工作区索引未成功登记", error.Message);
        Assert.Empty(System.IO.Directory.GetFiles(target, "*.jsonl", SearchOption.AllDirectories));
        using var check = Fixture.OpenDb(target);
        using var query = check.CreateCommand();
        query.CommandText = "SELECT id FROM sessions";
        using var rows = query.ExecuteReader();
        Assert.True(rows.Read());
        Assert.Equal("existing", rows.GetString(0));
        Assert.False(rows.Read());
    }

    [Fact]
    public async Task Unknown_required_package_features_are_rejected()
    {
        using var fixture = new Fixture();
        var source = await fixture.Source("codex");
        using var prep = await fixture.Service.PrepareAsync([source], null, CancellationToken.None);
        var path = fixture.Path("future.agentpack");
        await AgentPackage.WriteAsync(prep.Records, new HashSet<string>(), path, null, CancellationToken.None);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            var manifest = zip.GetEntry("manifest.json")!;
            System.Text.Json.Nodes.JsonNode value;
            using (var reader = new StreamReader(manifest.Open())) value = System.Text.Json.Nodes.JsonNode.Parse(reader.ReadToEnd())!;
            value["requiredFeatures"] = new System.Text.Json.Nodes.JsonArray("unrecognized-extension");
            manifest.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open());
            writer.Write(value.ToJsonString());
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => AgentPackage.OpenAsync(path, CancellationToken.None));
    }

    [Fact]
    public async Task WorkBuddy_reasoning_is_a_separate_native_block_in_its_original_turn()
    {
        using var fixture = new Fixture();
        var source = await fixture.Source("codex");
        var body = System.IO.Path.Combine(source.Locator.SourceRoot, source.Locator.RelativePath);
        File.AppendAllText(body, Fixture.CodexRow("response_item", new { type = "message", role = "user",
            content = new[] { new { type = "input_text", text = "second question" } } }) +
            Fixture.CodexRow("response_item", new { type = "reasoning", id = "r2",
                summary = new[] { new { type = "summary_text", text = "second summary" } }, encrypted_content = "DO_NOT_IMPORT_RAW_CONTENT" }) +
            Fixture.CodexRow("response_item", new { type = "message", role = "assistant",
                content = new[] { new { type = "output_text", text = "second answer" } } }));
        using var prepared = await fixture.Service.PrepareAsync([source], null, default);
        var pack = fixture.Path("reasoning.agentpack");
        await AgentPackage.WriteAsync(prepared.Records, new HashSet<string>(), pack, null, default);
        using var package = await AgentPackage.OpenAsync(pack, default);
        var target = fixture.Directory("target");
        fixture.Database(target);
        var receipt = Assert.Single(await fixture.Service.ImportAsync(package, "workbuddy", target, fixture.Directory("restore"), null, default));
        var imported = Assert.Single((await fixture.WorkBuddy.ScanAsync(target, false, default)).Records);
        var nativePath = System.IO.Path.Combine(target, imported.Locator.RelativePath);
        var text = File.ReadAllText(nativePath);
        Assert.DoesNotContain("DO_NOT_IMPORT_RAW_CONTENT", text);
        Assert.DoesNotContain("[历史思考摘要", text);
        var rows = File.ReadLines(nativePath).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        var reasoning = rows.Where(r => r.GetProperty("type").GetString() == "reasoning").ToArray();
        Assert.Equal(2, reasoning.Length);
        var requestIds = new HashSet<string>();
        foreach (var row in reasoning)
        {
            var id = row.GetProperty("providerData").GetProperty("conversationRequestId").GetString()!;
            Assert.True(requestIds.Add(id));
            Assert.Equal("reasoning_text", row.GetProperty("rawContent")[0].GetProperty("type").GetString());
            var summary = row.GetProperty("rawContent")[0].GetProperty("text").GetString();
            Assert.Equal(summary, row.GetProperty("content")[0].GetProperty("text").GetString());
            var messages = rows.Where(r => r.GetProperty("type").GetString() == "message" &&
                r.GetProperty("providerData").GetProperty("conversationRequestId").GetString() == id).ToArray();
            Assert.Contains(messages, r => r.GetProperty("role").GetString() == "user");
            Assert.Contains(messages, r => r.GetProperty("role").GetString() == "assistant");
            Assert.DoesNotContain(messages, r => r.GetProperty("content")[0].GetProperty("text").GetString() == summary);
            Assert.Contains(rows, r => r.GetProperty("id").GetString() == row.GetProperty("parentId").GetString());
        }
        Assert.Equal("workbuddy-native-tools-v3", receipt.ConversionRevision);
        Assert.Contains("synthetic reasoning summary", File.ReadAllText(System.IO.Path.Combine(receipt.Workspace, "archive", "record.json")));
    }

    [Theory]
    [InlineData("workbuddy", "readable-text-v1")]
    [InlineData("workbuddy", "workbuddy-native-reasoning-v2")]
    [InlineData("codex", "readable-text-v1")]
    public async Task New_conversion_creates_new_session_without_overwriting_or_skipping_old_import(string agent, string oldRevision)
    {
        using var fixture = new Fixture();
        var source = await fixture.Source("codex");
        using var prepared = await fixture.Service.PrepareAsync([source], null, default);
        var path = fixture.Path("original.agentpack");
        await AgentPackage.WriteAsync(prepared.Records, new HashSet<string>(), path, null, default);
        using var package = await AgentPackage.OpenAsync(path, default);
        var target = fixture.Directory("target");
        var restore = fixture.Directory("restore");
        if (agent == "workbuddy") fixture.Database(target);
        IRecordTransferAdapter adapter = agent == "codex" ? fixture.Codex : fixture.WorkBuddy;
        var legacyService = new RecordTransferService([new LegacyAdapter(adapter, oldRevision)]);
        var old = Assert.Single(await legacyService.ImportAsync(package, agent, target, restore, null, default));
        var oldRecord = Assert.Single((await adapter.ScanAsync(target, false, default)).Records);
        var oldBody = System.IO.Path.Combine(target, oldRecord.Locator.RelativePath);
        var oldBytes = File.ReadAllBytes(oldBody);
        var newer = Assert.Single(await fixture.Service.ImportAsync(package, agent, target, restore, null, default));
        Assert.NotEqual(old.NativeId, newer.NativeId);
        Assert.NotEqual(old.Workspace, newer.Workspace);
        Assert.Equal(oldBytes, File.ReadAllBytes(oldBody));
        var again = Assert.Single(await fixture.Service.ImportAsync(package, agent, target, restore, null, default));
        Assert.Equal(newer.NativeId, again.NativeId);
        Assert.Contains("跳过", again.Message);
        Assert.Equal(2, (await adapter.ScanAsync(target, false, default)).Records.Count);
    }

    [Fact]
    public void Receipts_without_a_conversion_revision_remain_readable()
    {
        var receipt = new ImportReceipt("p", "r", "codex", "synthetic", "id", "workspace", "complete", DateTimeOffset.UnixEpoch, "done");
        var json = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(receipt, AgentPackage.Json))!;
        json.AsObject().Remove("conversionRevision");
        Assert.Equal("readable-text-v1", JsonSerializer.Deserialize<ImportReceipt>(json.ToJsonString(), AgentPackage.Json)!.ConversionRevision);
    }

    [Fact]
    public async Task Tool_cards_are_terminal_and_keep_unstructured_text_without_inventing_arguments()
    {
        using var fixture = new Fixture();
        var target = fixture.Directory("target");
        var workspace = fixture.Directory("workspace");
        fixture.Database(target);
        var source = await fixture.Source("codex");
        using var capture = await fixture.Service.PrepareAsync([source], null, default);
        var path = fixture.Path("original.agentpack");
        await AgentPackage.WriteAsync(capture.Records, new HashSet<string>(), path, null, default);
        using var package = await AgentPackage.OpenAsync(path, default);
        var tools = new[] {
            new RecordEntry("reused-id", RecordEntryKind.Tool, null, "执行命令", "New-Item SHOULD_NOT_EXECUTE\n\nexit code 1\n原始失败输出", 2),
            new RecordEntry("reused-id", RecordEntryKind.Tool, null, "未知工具", "{\"command\":\"do-not-execute\"}\n\n输入与结果分界未知", 4),
        };
        var entries = new[] {
            new RecordEntry("u1", RecordEntryKind.User, null, "你", "first question", 1), tools[0],
            new RecordEntry("u2", RecordEntryKind.User, null, "你", "second question", 3), tools[1],
        };
        var result = await fixture.WorkBuddy.ImportAsync(new(Guid.NewGuid().ToString(), target, workspace,
            "tool-only turns", package.Records[0], entries), default);
        var rows = File.ReadLines(result.RecordPath).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        var calls = rows.Where(r => r.GetProperty("type").GetString() == "function_call").ToArray();
        var outputs = rows.Where(r => r.GetProperty("type").GetString() == "function_call_result").ToArray();
        Assert.Equal(2, calls.Length);
        Assert.Equal(2, outputs.Length);
        Assert.Equal(2, calls.Select(r => r.GetProperty("callId").GetString()).Distinct().Count());
        Assert.Equal(2, rows.Count(r => r.GetProperty("type").GetString() == "acp-terminal-state"));
        Assert.DoesNotContain(rows, r => r.GetProperty("type").GetString() == "message" && r.GetProperty("role").GetString() == "assistant");
        for (var i = 0; i < calls.Length; i++)
        {
            var call = calls[i];
            var output = Assert.Single(outputs, r => r.GetProperty("callId").GetString() == call.GetProperty("callId").GetString());
            Assert.Equal("completed", call.GetProperty("status").GetString());
            Assert.Equal("completed", output.GetProperty("status").GetString());
            Assert.Equal(call.GetProperty("id").GetString(), output.GetProperty("parentId").GetString());
            Assert.Equal(call.GetProperty("providerData").GetProperty("conversationRequestId").GetString(),
                output.GetProperty("providerData").GetProperty("conversationRequestId").GetString());
            Assert.False(call.GetProperty("providerData").GetProperty("originalStatusKnown").GetBoolean());
            using var input = JsonDocument.Parse(call.GetProperty("arguments").GetString()!);
            Assert.True(input.RootElement.GetProperty("archiveOnly").GetBoolean());
            Assert.False(input.RootElement.TryGetProperty("command", out _));
            Assert.Equal(tools[i].Text, output.GetProperty("output").GetProperty("text").GetString());
        }
        var record = Assert.Single((await fixture.WorkBuddy.ScanAsync(target, false, default)).Records);
        using var restored = await fixture.Service.PrepareAsync([record], null, default);
        var restoredTools = restored.Records[0].Entries.Where(e => e.Kind == RecordEntryKind.Tool).ToArray();
        Assert.Equal(tools.Select(e => (e.Label, e.Text)), restoredTools.Select(e => (e.Label, e.Text)));
        Assert.DoesNotContain(restored.Records[0].Notices, n => n.Code == "unsupported_items");
        Assert.False(File.Exists(fixture.Path("SHOULD_NOT_EXECUTE")));
    }

    [Theory]
    [InlineData("codex", "codex")]
    [InlineData("codex", "workbuddy")]
    [InlineData("workbuddy", "codex")]
    [InlineData("workbuddy", "workbuddy")]
    public async Task Reexporting_imported_tools_does_not_grow_metadata_or_card_count(string firstTarget, string secondTarget)
    {
        using var fixture = new Fixture();
        var source = await fixture.Source("codex");
        using var prepared = await fixture.Service.PrepareAsync([source], null, default);
        var firstPack = fixture.Path("first.agentpack");
        await AgentPackage.WriteAsync(prepared.Records, new HashSet<string>(), firstPack, null, default);
        using var first = await AgentPackage.OpenAsync(firstPack, default);
        var target = fixture.Directory("target");
        if (firstTarget == "workbuddy") fixture.Database(target);
        IRecordTransferAdapter firstAdapter = firstTarget == "codex" ? fixture.Codex : fixture.WorkBuddy;
        IRecordTransferAdapter secondAdapter = secondTarget == "codex" ? fixture.Codex : fixture.WorkBuddy;
        var receipt = Assert.Single(await fixture.Service.ImportAsync(first, firstTarget, target, fixture.Directory("restore"), null, default));
        var imported = Assert.Single((await firstAdapter.ScanAsync(target, false, default)).Records);
        using var recaptured = await fixture.Service.PrepareAsync([imported], null, default);
        var secondPack = fixture.Path("second.agentpack");
        await AgentPackage.WriteAsync(recaptured.Records, new HashSet<string>(), secondPack, null, default);
        using var second = await AgentPackage.OpenAsync(secondPack, default);
        var originalTool = Assert.Single(first.Records[0].Entries, e => e.Kind == RecordEntryKind.Tool);
        var reexported = Assert.Single(second.Records[0].Entries, e => e.Kind == RecordEntryKind.Tool);
        Assert.Equal((originalTool.Label, originalTool.Text), (reexported.Label, reexported.Text));
        var other = fixture.Directory("other-target");
        if (secondTarget == "workbuddy") fixture.Database(other);
        await fixture.Service.ImportAsync(second, secondTarget, other, fixture.Directory("other-restore"), null, default);
        var secondImported = Assert.Single((await secondAdapter.ScanAsync(other, false, default)).Records);
        var preview = await secondAdapter.ReadAsync(secondImported.Locator, default);
        var secondTool = Assert.Single(preview.Entries, e => e.Kind == RecordEntryKind.Tool);
        Assert.Equal((originalTool.Label, originalTool.Text), (secondTool.Label, secondTool.Text));
        Assert.DoesNotContain("archiveOnly", secondTool.Text);
        Assert.Equal("synthetic reasoning summary", Assert.Single(preview.Entries, e => e.Kind == RecordEntryKind.Reasoning).Text);
        Assert.Single(preview.Entries, e => e.Kind == RecordEntryKind.Assistant);
        Assert.True(File.Exists(System.IO.Path.Combine(receipt.Workspace, "archive", "record.json")));
    }

    [Theory]
    [InlineData(NativeHistorySupport.None)]
    [InlineData(NativeHistorySupport.Tools)]
    [InlineData(NativeHistorySupport.Reasoning)]
    public async Task Missing_native_support_rejects_the_package_before_any_target_or_restore_writes(NativeHistorySupport support)
    {
        using var fixture = new Fixture();
        var source = await fixture.Source("workbuddy");
        using var capture = await fixture.Service.PrepareAsync([source], null, default);
        var path = fixture.Path("typed.agentpack");
        await AgentPackage.WriteAsync(capture.Records, new HashSet<string>(), path, null, default);
        using var package = await AgentPackage.OpenAsync(path, default);
        var service = new RecordTransferService([new LegacyAdapter(fixture.Codex, "unverified-target", support)]);
        var target = fixture.Path("uncreated-target");
        var restore = fixture.Path("uncreated-restore");
        await Assert.ThrowsAsync<NotSupportedException>(() => service.ImportAsync(package, "codex", target, restore, null, default));
        Assert.False(System.IO.Directory.Exists(target));
        Assert.False(System.IO.Directory.Exists(restore));
        Assert.Empty(fixture.Native.Registered);
    }

    [Fact]
    public async Task Codex_native_items_preserve_order_unique_ids_and_closed_tool_and_reasoning_only_turns()
    {
        using var fixture = new Fixture();
        var source = await fixture.Source("workbuddy");
        using var capture = await fixture.Service.PrepareAsync([source], null, default);
        var pack = fixture.Path("source.agentpack");
        await AgentPackage.WriteAsync(capture.Records, new HashSet<string>(), pack, null, default);
        using var package = await AgentPackage.OpenAsync(pack, default);
        RecordEntry[] entries = [
            new("same", RecordEntryKind.User, null, "你", "first question", 1),
            new("same", RecordEntryKind.Tool, null, "未知工具", "New-Item SHOULD_NOT_EXECUTE\n\nexit 1; 原始失败输出", 2),
            new("same", RecordEntryKind.User, null, "你", "second question", 3),
            new("same", RecordEntryKind.Reasoning, null, "思考", "only visible summary", 4),
        ];
        var target = fixture.Directory("target");
        var result = await fixture.Codex.ImportAsync(new(Guid.NewGuid().ToString(), target, fixture.Directory("restored"),
            "closed history", package.Records[0], entries), default);
        var rows = File.ReadLines(result.RecordPath).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        Assert.Equal("paginated", rows[0].GetProperty("payload").GetProperty("history_mode").GetString());
        Assert.Equal(Enumerable.Range(0, rows.Length).Select(i => (long)i), rows.Select(r => r.GetProperty("ordinal").GetInt64()));
        var events = rows.Where(r => r.GetProperty("type").GetString() == "event_msg").Select(r => r.GetProperty("payload")).ToArray();
        Assert.Equal(2, events.Count(e => e.GetProperty("type").GetString() == "task_complete"));
        var items = events.Where(e => e.GetProperty("type").GetString() == "item_completed").Select(e => e.GetProperty("item")).ToArray();
        Assert.Equal(new[] { "UserMessage", "DynamicToolCall", "UserMessage", "Reasoning" }, items.Select(i => i.GetProperty("type").GetString()));
        Assert.Equal(entries.Length, items.Select(i => i.GetProperty("id").GetString()).Distinct().Count());
        var tool = items[1];
        Assert.Equal("completed", tool.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, tool.GetProperty("success").ValueKind);
        Assert.True(tool.GetProperty("arguments").GetProperty("archiveOnly").GetBoolean());
        Assert.False(tool.GetProperty("arguments").TryGetProperty("command", out _));
        Assert.Equal(entries[1].Text, tool.GetProperty("content_items")[0].GetProperty("text").GetString());
        Assert.Empty(items[3].GetProperty("raw_content").EnumerateArray());
        var responses = rows.Where(r => r.GetProperty("type").GetString() == "response_item").Select(r => r.GetProperty("payload")).ToArray();
        var call = Assert.Single(responses, r => r.GetProperty("type").GetString() == "function_call");
        var output = Assert.Single(responses, r => r.GetProperty("type").GetString() == "function_call_output");
        Assert.Equal(call.GetProperty("call_id").GetString(), output.GetProperty("call_id").GetString());
        var record = Assert.Single((await fixture.Codex.ScanAsync(target, false, default)).Records);
        using var restored = await fixture.Service.PrepareAsync([record], null, default);
        Assert.Equal(entries.Select(e => (e.Kind, e.Text)), restored.Records[0].Entries.Select(e => (e.Kind, e.Text)));
        Assert.DoesNotContain(restored.Records[0].Notices, n => n.Code == "unsupported_items");
        Assert.False(File.Exists(fixture.Path("SHOULD_NOT_EXECUTE")));
        Assert.False(File.Exists(fixture.Path("restored/SHOULD_NOT_EXECUTE")));
    }

    [Theory]
    [InlineData("codex")]
    [InlineData("workbuddy")]
    public async Task Old_WorkBuddy_packages_normalize_user_wrappers_without_changing_archives_or_prior_imports(string targetAgent)
    {
        using var fixture = new Fixture();
        var source = await fixture.Source("workbuddy");
        using var capture = await fixture.Service.PrepareAsync([source], null, default);
        const string question = "synthetic question with <xml> & C:\\example";
        const string original = "<system-reminder data-role=\"user-context\">synthetic mode</system-reminder>\n" +
            "<system-reminder data-role=\"additional-data\">synthetic date</system-reminder>\n<user_query>" + question + "</user_query>";
        var oldCapture = capture.Records[0] with { Entries = capture.Records[0].Entries.Select(e =>
            e.Kind == RecordEntryKind.User ? e with { Text = original } : e).ToArray() };
        var path = fixture.Path("old-workbuddy.agentpack");
        await AgentPackage.WriteAsync([oldCapture], new HashSet<string>(), path, null, default);
        var originalPackageBytes = File.ReadAllBytes(path);
        using var package = await AgentPackage.OpenAsync(path, default);
        var target = fixture.Directory("target");
        if (targetAgent == "workbuddy") fixture.Database(target);
        IRecordTransferAdapter adapter = targetAgent == "codex" ? fixture.Codex : fixture.WorkBuddy;
        var restore = fixture.Directory("restored");
        // Simulate the old orchestrator without a source normalizer, retaining the same target revision.
        var oldAdapter = new LegacyAdapter(adapter, (await adapter.InspectTargetAsync(target, default)).ConversionRevision);
        var previousService = new RecordTransferService([oldAdapter]);
        var previous = Assert.Single(await previousService.ImportAsync(package, targetAgent, target, restore, null, default));
        var previousRecord = Assert.Single((await adapter.ScanAsync(target, false, default)).Records);
        var previousBody = System.IO.Path.Combine(target, previousRecord.Locator.RelativePath);
        var previousBytes = File.ReadAllBytes(previousBody);
        var receipt = Assert.Single(await fixture.Service.ImportAsync(package, targetAgent, target, restore, null, default));
        Assert.NotEqual(previous.NativeId, receipt.NativeId);
        Assert.Equal(previousBytes, File.ReadAllBytes(previousBody));
        var imported = Assert.Single((await adapter.ScanAsync(target, false, default)).Records, r => r.Locator.NativeId == receipt.NativeId);
        if (targetAgent == "workbuddy")
        {
            var rows = File.ReadLines(System.IO.Path.Combine(target, imported.Locator.RelativePath))
                .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
            var userTexts = rows.Where(r => r.GetProperty("type").GetString() == "message" && r.GetProperty("role").GetString() == "user")
                .SelectMany(r => r.GetProperty("content").EnumerateArray()).Select(c => c.GetProperty("text").GetString()).ToArray();
            Assert.Contains(question, userTexts);
            Assert.DoesNotContain(original, userTexts);
        }
        var preview = await adapter.ReadAsync(imported.Locator, default);
        Assert.Contains(preview.Entries, e => e.Kind == RecordEntryKind.User && e.Text == question);
        Assert.DoesNotContain(preview.Entries, e => e.Text.Contains("<system-reminder", StringComparison.Ordinal));
        Assert.Single(preview.Entries, e => e.Kind == RecordEntryKind.Tool);
        Assert.Single(preview.Entries, e => e.Kind == RecordEntryKind.Reasoning);
        using var archived = JsonDocument.Parse(File.ReadAllText(System.IO.Path.Combine(receipt.Workspace, "archive", "record.json")));
        Assert.Contains(archived.RootElement.GetProperty("entries").EnumerateArray(), e => e.GetProperty("text").GetString() == original);
        Assert.Equal(originalPackageBytes, File.ReadAllBytes(path));
        var again = Assert.Single(await fixture.Service.ImportAsync(package, targetAgent, target, restore, null, default));
        Assert.Equal(receipt.NativeId, again.NativeId);
        Assert.Contains("跳过", again.Message);
    }

    [Theory]
    [InlineData("codex", "")]
    [InlineData("workbuddy", "")]
    [InlineData("antigravity", "")]
    [InlineData("dsh", "")]
    [InlineData("codex", " \r\n\t ")]
    [InlineData("workbuddy", " \r\n\t ")]
    [InlineData("antigravity", " \r\n\t ")]
    [InlineData("dsh", " \r\n\t ")]
    public async Task Old_dsh_packages_omit_empty_reasoning_preserving_history_archives_and_failed_receipts(string targetAgent, string empty)
    {
        using var fixture = new Fixture();
        var source = await fixture.Source("dsh");
        using var capture = await fixture.Service.PrepareAsync([source], null, default);
        var entries = capture.Records[0].Entries.ToList();
        entries.Insert(entries.Count - 1, new("empty-reasoning", RecordEntryKind.Reasoning, null, "思考摘要", empty, 99));
        var oldCapture = capture.Records[0] with { Entries = entries };
        var path = fixture.Path("old-dsh.agentpack");
        await AgentPackage.WriteAsync([oldCapture], new HashSet<string>(), path, null, default);
        var originalPackageBytes = File.ReadAllBytes(path);
        using var package = await AgentPackage.OpenAsync(path, default);
        var target = fixture.Directory("target");
        if (targetAgent == "workbuddy") fixture.Database(target);
        if (targetAgent == "antigravity") SyntheticAntigravity.CreateIndex(target);
        IRecordTransferAdapter adapter = targetAgent switch {
            "codex" => fixture.Codex, "workbuddy" => fixture.WorkBuddy, "dsh" => fixture.Dsh, _ => fixture.Antigravity };
        var restore = fixture.Directory("restored");
        string? failedWorkspace = null;
        Dictionary<string, byte[]> failedFiles = [];
        if (targetAgent == "workbuddy")
        {
            // No source adapter reproduces the old conversion and its exact read-back failure.
            var oldService = new RecordTransferService([fixture.WorkBuddy]);
            var error = await Assert.ThrowsAsync<IOException>(() => oldService.ImportAsync(package, targetAgent, target, restore, null, default));
            Assert.Contains("类型或正文不匹配", error.Message);
            failedWorkspace = Assert.Single(System.IO.Directory.GetDirectories(restore));
            failedFiles = System.IO.Directory.GetFiles(failedWorkspace, "*", SearchOption.AllDirectories)
                .ToDictionary(f => f, File.ReadAllBytes);
            Assert.Empty((await adapter.ScanAsync(target, false, default)).Records);
        }
        var receipt = Assert.Single(await fixture.Service.ImportAsync(package, targetAgent, target, restore, null, default));
        Assert.Equal("complete", receipt.State);
        Assert.NotEqual(failedWorkspace, receipt.Workspace);
        foreach (var file in failedFiles) Assert.Equal(file.Value, File.ReadAllBytes(file.Key));
        var imported = Assert.Single((await adapter.ScanAsync(target, false, default)).Records);
        var preview = await adapter.ReadAsync(imported.Locator, default);
        // The first entry is the migration context; every actual history item retains its order/type/body.
        Assert.Equal(capture.Records[0].Entries.Select(e => (e.Kind, e.Text)), preview.Entries.Skip(1).Select(e => (e.Kind, e.Text)));
        Assert.Single(preview.Entries, e => e.Kind == RecordEntryKind.Reasoning);
        Assert.Single(preview.Entries, e => e.Kind == RecordEntryKind.Tool);
        Assert.Equal(AgentPackage.SerializeRecord(package.Records[0]),
            File.ReadAllBytes(System.IO.Path.Combine(receipt.Workspace, "archive", "record.json")));
        var raw = Assert.Single(package.Records[0].Sources);
        Assert.Equal(File.ReadAllBytes(package.BlobPath(raw.Blob)),
            File.ReadAllBytes(System.IO.Path.Combine(receipt.Workspace, "archive", "0001_" + raw.Name)));
        Assert.Equal(originalPackageBytes, File.ReadAllBytes(path));
        var again = Assert.Single(await fixture.Service.ImportAsync(package, targetAgent, target, restore, null, default));
        Assert.Equal(receipt.NativeId, again.NativeId);
        Assert.Contains("跳过", again.Message);
        Assert.Single((await adapter.ScanAsync(target, false, default)).Records);
        using var reexport = await fixture.Service.PrepareAsync([imported], null, default);
        Assert.Equal(preview.Entries.Select(e => (e.Kind, e.Text)), reexport.Records[0].Entries.Select(e => (e.Kind, e.Text)));
    }

    // Reproduce old conversion revisions in synthetic fixtures; capability overrides exercise the import gate.
    private sealed class LegacyAdapter(IRecordTransferAdapter current, string revision, NativeHistorySupport? support = null) : IRecordTransferAdapter
    {
        public AgentRecordBridge.Domain.Agents.AgentDescriptor Descriptor => current.Descriptor;
        public string GetDefaultSourcePath() => "synthetic-unused";
        public Task<RecordScanResult> ScanAsync(string root, bool archived, CancellationToken token) => current.ScanAsync(root, archived, token);
        public Task<RecordPreview> ReadAsync(RecordLocator locator, CancellationToken token) => current.ReadAsync(locator, token);
        public Task<RecordCapture> CaptureAsync(RecordSummary record, string stage, CancellationToken token) => current.CaptureAsync(record, stage, token);
        public async Task<ImportTarget> InspectTargetAsync(string root, CancellationToken token) =>
            (await current.InspectTargetAsync(root, token)) with { ConversionRevision = revision,
                NativeHistory = support ?? (NativeHistorySupport.Reasoning | NativeHistorySupport.Tools) };
        public Task<NativeImportResult> ImportAsync(NativeImportRequest request, CancellationToken token) => current.ImportAsync(request with {
            Entries = request.Entries.Select(e => e.Kind == RecordEntryKind.Tool
                ? e with { Kind = RecordEntryKind.Assistant, Text = "[历史工具记录] " + e.Text }
                : e.Kind == RecordEntryKind.Reasoning && revision == "readable-text-v1"
                ? e with { Kind = RecordEntryKind.Assistant, Text = "[历史思考摘要] " + e.Text } : e).ToArray() }, token);
    }

    private sealed class NativeStub : ICodexNativeClient
    {
        public List<string> Registered { get; } = [];
        public bool Fail { get; set; }
        public bool ExecutableFound { get; set; } = true;
        public bool UnreadableVersion { get; set; }
        public bool Compatible { get; set; } = true;
        public int Checks { get; private set; }
        public string Version { get; set; } = "0.171.0-alpha.13.2";
        public string? FindExecutable() => ExecutableFound ? "synthetic-test-no-process" : null;
        public Task<string> GetVersionAsync(CancellationToken token) => UnreadableVersion
            ? throw new IOException("synthetic version metadata unavailable") : Task.FromResult(Version);
        public Task CheckCompatibilityAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Checks++;
            if (!Compatible) throw new IOException("synthetic incompatible protocol");
            return Task.CompletedTask;
        }
        public Task RegisterAsync(string root, string path, string id, string workspace, string title, IReadOnlyList<RecordEntry> entries, CancellationToken token)
        {
            Assert.True(File.Exists(path));
            Registered.Add(id);
            if (Fail) throw new IOException("synthetic registration failure");
            return Task.CompletedTask;
        }
    }

    private sealed class WorkBuddyVersionStub(string? version = "5.11.3") : IWorkBuddyInstallation
    {
        public string? Version() => version;
    }

    private sealed class UnreadableWorkBuddyInstallation : IWorkBuddyInstallation
    {
        public string? Version() => throw new UnauthorizedAccessException("synthetic inaccessible install metadata");
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AgentRecordBridge.Tests", Guid.NewGuid().ToString("N"));
        public NativeStub Native { get; } = new();
        public CodexAdapter Codex { get; }
        public WorkBuddyAdapter WorkBuddy { get; } = new(new WorkBuddyVersionStub());
        public AntigravityAdapter Antigravity { get; } = new(new SyntheticAntigravity());
        public DshAdapter Dsh { get; } = new(new SyntheticDshInstallation());
        public RecordTransferService Service { get; }
        public Fixture()
        {
            System.IO.Directory.CreateDirectory(Root);
            Codex = new(Native);
            Service = new(new IAgentAdapter[] { Codex, WorkBuddy, Antigravity, Dsh });
        }
        public string Path(string relative) => System.IO.Path.Combine(Root, relative);
        public string Directory(string relative) { var path = Path(relative); System.IO.Directory.CreateDirectory(path); return path; }
        public string Write(string relative, string text)
        {
            var path = Path(relative); System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text, new UTF8Encoding(false)); return path;
        }
        public async Task<RecordSummary> Source(string agent)
        {
            var root = Directory(agent);
            var cwd = Directory("workspace");
            var file = Write("workspace/attachment.txt", "synthetic attachment bytes");
            var missing = Path("workspace/deleted.txt");
            var text = $"synthetic question [attachment](<{file}>) [deleted](<{missing}>)";
            var id = Guid.NewGuid().ToString();
            if (agent is "antigravity" or "dsh")
            {
                if (agent == "antigravity") SyntheticAntigravity.CreateIndex(root);
                var request = SyntheticAntigravity.Request(root);
                request = request with { Workspace = cwd, Entries = request.Entries.Select(e => e.Kind == RecordEntryKind.User ? e with { Text = text } : e).ToArray() };
                IRecordTransferAdapter adapter = agent == "dsh" ? Dsh : Antigravity;
                await adapter.ImportAsync(request, default);
                return Assert.Single((await adapter.ScanAsync(root, false, default)).Records);
            }
            if (agent == "codex")
            {
                Write("codex/sessions/rollout-" + id + ".jsonl",
                    CodexRow("session_meta", new { id, cwd, timestamp = "2026-12-01T00:00:00Z", cli_version = "synthetic" }) +
                    CodexRow("response_item", new { type = "message", role = "user", content = new[] { new { type = "input_text", text } } }) +
                    CodexRow("response_item", new { type = "reasoning", id = "r", summary = new[] { new { type = "summary_text", text = "synthetic reasoning summary" } } }) +
                    CodexRow("response_item", new { type = "function_call", id = "tool", name = "PowerShell", arguments = "New-Item " + Path("SHOULD_NOT_EXECUTE") }) +
                    CodexRow("response_item", new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "synthetic answer" } } }));
                return Assert.Single((await Codex.ScanAsync(root, false, CancellationToken.None)).Records);
            }
            Write("workbuddy/projects/workspace/" + id + ".jsonl",
                WbRow(new { type = "session-meta", id = id + "-meta", sessionId = id, timestamp = 1796083200000L, meta = new { cwd } }) +
                WbRow(new { type = "message", id = "u", sessionId = id, cwd, role = "user", content = new[] { new { type = "input_text", text } } }) +
                WbRow(new { type = "reasoning", id = "r", sessionId = id, cwd, content = new[] { new { type = "input_text", text = "synthetic reasoning summary" } } }) +
                WbRow(new { type = "function_call", id = "tool", sessionId = id, cwd, callId = "tool", name = "PowerShell", arguments = new { command = "New-Item " + Path("SHOULD_NOT_EXECUTE") } }) +
                WbRow(new { type = "message", id = "a", sessionId = id, cwd, role = "assistant", content = new[] { new { type = "output_text", text = "synthetic answer" } } }));
            return Assert.Single((await WorkBuddy.ScanAsync(root, false, CancellationToken.None)).Records);
        }
        public static string CodexRow(string type, object payload) => JsonSerializer.Serialize(new { timestamp = "2026-12-01T00:00:00Z", type, payload }) + "\n";
        private static string WbRow(object value) => JsonSerializer.Serialize(value) + "\n";
        public void Database(string root)
        {
            using var db = OpenDb(root);
            using var command = db.CreateCommand();
            command.CommandText = """
                CREATE TABLE sessions(id TEXT PRIMARY KEY,cwd TEXT NOT NULL,user_id TEXT NOT NULL,title TEXT,custom_title TEXT,
                status TEXT NOT NULL,created_at INTEGER NOT NULL,updated_at INTEGER NOT NULL,last_activity_at INTEGER,deleted_at INTEGER,
                transport TEXT NOT NULL DEFAULT 'local',session_settings TEXT,permission_mode TEXT);
                CREATE TABLE workspaces(path TEXT PRIMARY KEY,last_opened_at INTEGER NOT NULL);
                INSERT INTO sessions(id,cwd,user_id,title,status,created_at,updated_at) VALUES('existing','synthetic','test-owner','existing title','completed',1,1);
                """;
            command.ExecuteNonQuery();
        }
        public static SqliteConnection OpenDb(string root)
        {
            var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = System.IO.Path.Combine(root, "workbuddy.db"), Pooling = false }.ToString());
            db.Open(); return db;
        }
        public void Dispose()
        {
            if (System.IO.Directory.Exists(Root)) System.IO.Directory.Delete(Root, true);
        }
    }
}
