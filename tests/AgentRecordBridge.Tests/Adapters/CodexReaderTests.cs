using System.Text;
using System.Text.Json;
using AgentRecordBridge.Adapters.Codex;
using AgentRecordBridge.Domain.Records;
using ZstdSharp;

namespace AgentRecordBridge.Tests.Adapters;

public sealed class CodexReaderTests
{
    [Fact]
    public async Task Resumed_segments_count_as_one_chat_and_recompression_does_not_select_an_old_segment()
    {
        using var home = new SyntheticHome();
        var old = home.Compress(home.Record("one", false));
        File.SetLastWriteTimeUtc(old, new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var latest = home.Write("sessions/resumed-one.jsonl", Row("session_meta", new
        {
            id = "one", cwd = home.Root, timestamp = "2026-12-02T00:00:00Z", history_mode = "paginated",
            history_base = new { thread_id = "one", end_ordinal_exclusive = 10, end_byte_offset = 500 },
        }) + Completed(new { type = "AgentMessage", id = "a", content = new[] { new { type = "Text", text = "new segment" } } }));
        var reader = new CodexAdapter();

        var scan = await reader.ScanAsync(home.Root, true, CancellationToken.None);
        var record = Assert.Single(scan.Records);
        Assert.Equal(2, scan.FilesExamined);
        Assert.Equal(Path.GetRelativePath(home.Root, latest), record.Locator.RelativePath);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), record.CreatedAt);
        Assert.Equal(new FileInfo(old).Length + new FileInfo(latest).Length, record.SourceBytes);
        Assert.Contains(scan.Notices, notice => notice.Code == "history_segments");
        var preview = await reader.ReadAsync(record.Locator, CancellationToken.None);
        Assert.Equal("new segment", Assert.Single(preview.Entries).Text);
        Assert.True(preview.IsPartial);
        Assert.Contains(preview.Notices, notice => notice.Code == "history_base_not_expanded");
    }

    [Fact]
    public async Task Archived_latest_segment_hides_its_older_active_segment_when_archives_are_excluded()
    {
        using var home = new SyntheticHome();
        home.Record("one", false);
        home.Compress(home.Write("archived_sessions/resumed-one.jsonl", Row("session_meta", new
        {
            id = "one", cwd = home.Root, timestamp = "2026-12-02T00:00:00Z",
        })));
        var reader = new CodexAdapter();
        var all = await reader.ScanAsync(home.Root, true, CancellationToken.None);
        Assert.True(Assert.Single(all.Records).IsArchived);
        Assert.Empty((await reader.ScanAsync(home.Root, false, CancellationToken.None)).Records);
    }

    [Fact]
    public async Task Compressed_active_and_archived_records_are_discovered_and_read_without_expanding_files()
    {
        using var home = new SyntheticHome();
        var active = home.Compress(home.Record("one", false, "paginated",
            Completed(new { type = "AgentMessage", id = "a", content = new[] { new { type = "Text", text = "compressed answer" } } })));
        home.Compress(home.Record("two", true));
        var original = File.ReadAllBytes(active);
        var reader = new CodexAdapter();

        var all = await reader.ScanAsync(home.Root, true, CancellationToken.None);
        Assert.Equal(2, all.Records.Count);
        Assert.Single(all.Records, record => record.IsArchived);
        var live = Assert.Single((await reader.ScanAsync(home.Root, false, CancellationToken.None)).Records);
        Assert.EndsWith(".jsonl.zst", live.Locator.RelativePath);
        var preview = await reader.ReadAsync(live.Locator, CancellationToken.None);
        Assert.Equal("compressed answer", Assert.Single(preview.Entries).Text);
        Assert.Equal(original, File.ReadAllBytes(active));
        Assert.False(File.Exists(active[..^4]));
    }

    [Fact]
    public async Task Plain_representation_wins_over_a_stale_compressed_sibling_without_duplicates()
    {
        using var home = new SyntheticHome();
        var path = home.Record("one", false, "paginated",
            Completed(new { type = "AgentMessage", id = "a", content = new[] { new { type = "Text", text = "old compressed" } } }));
        home.Compress(path, keepPlain: true);
        home.Record("one", false, "paginated",
            Completed(new { type = "AgentMessage", id = "a", content = new[] { new { type = "Text", text = "current plain" } } }));
        var reader = new CodexAdapter();
        var record = Assert.Single((await reader.ScanAsync(home.Root, true, CancellationToken.None)).Records);
        var preview = await reader.ReadAsync(record.Locator, CancellationToken.None);
        Assert.EndsWith(".jsonl", record.Locator.RelativePath);
        Assert.Equal("current plain", Assert.Single(preview.Entries).Text);
    }

    [Fact]
    public async Task A_scanned_plain_locator_survives_Codex_compressing_the_file()
    {
        using var home = new SyntheticHome();
        var path = home.Record("one", false, "paginated",
            Completed(new { type = "UserMessage", id = "u", content = new[] { new { type = "text", text = "still available" } } }));
        var reader = new CodexAdapter();
        var record = Assert.Single((await reader.ScanAsync(home.Root, true, CancellationToken.None)).Records);
        home.Compress(path);
        var preview = await reader.ReadAsync(record.Locator, CancellationToken.None);
        Assert.Equal("still available", Assert.Single(preview.Entries).Text);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Concatenated_Zstandard_frames_and_a_skippable_frame_are_read()
    {
        using var home = new SyntheticHome();
        var path = home.Record("one", false, "paginated");
        using var compressor = new Compressor();
        using (var output = File.Create(path + ".zst"))
        {
            output.Write(compressor.Wrap(File.ReadAllBytes(path)));
            output.Write(compressor.Wrap(Encoding.UTF8.GetBytes(Completed(new { type = "AgentMessage", id = "a", content = new[] { new { type = "Text", text = "second frame" } } }))));
            output.Write(new byte[] { 0x50, 0x2A, 0x4D, 0x18, 0, 0, 0, 0 });
        }
        File.Delete(path);
        var preview = await ReadOnlyRecord(home);
        Assert.Equal("second frame", Assert.Single(preview.Entries).Text);
        Assert.DoesNotContain(preview.Notices, notice => notice.Code == "compressed_read_error");
    }

    [Fact]
    public async Task Corrupt_compressed_file_does_not_hide_other_sessions()
    {
        using var home = new SyntheticHome();
        home.Record("one", false);
        home.Write("sessions/corrupt.jsonl.zst", "invalid compressed data");
        var result = await new CodexAdapter().ScanAsync(home.Root, true, CancellationToken.None);
        Assert.Single(result.Records);
        Assert.Contains(result.Notices, notice => notice.Code == "record_unreadable");
    }

    [Fact]
    public async Task Highly_compressed_content_is_bounded_by_expanded_size()
    {
        using var home = new SyntheticHome();
        var path = home.Record("one", false, "paginated",
            Completed(new { type = "UserMessage", id = "u", content = new[] { new { type = "text", text = "before limit" } } }));
        using (var output = File.Create(path + ".zst"))
        using (var compressed = new CompressionStream(output, leaveOpen: true))
        {
            compressed.Write(File.ReadAllBytes(path));
            var chunk = Enumerable.Repeat((byte)' ', 1024 * 1024).ToArray();
            for (var i = 0; i < 65; i++) compressed.Write(chunk);
        }
        File.Delete(path);
        var preview = await ReadOnlyRecord(home);
        Assert.Contains(preview.Entries, entry => entry.Text == "before limit");
        Assert.True(preview.IsPartial);
        Assert.Contains(preview.Notices, notice => notice.Code == "preview_limit");
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Scan_uses_last_valid_title_filters_archives_and_is_read_only()
    {
        using var home = new SyntheticHome();
        var active = home.Record("one", false);
        home.Record("two", true);
        home.Write("sessions/broken.jsonl", "not a rollout\n");
        home.Write("session_index.jsonl", Line(new { id = "one", thread_name = "old", updated_at = "2026-12-01T00:00:00Z" }) +
            Line(new { id = "one", thread_name = "latest appended", updated_at = "2020-01-01T00:00:00Z" }) + "{unfinished");
        var before = File.ReadAllBytes(active);
        var reader = new CodexAdapter();

        var result = await reader.ScanAsync(home.Root, false, CancellationToken.None);
        Assert.Equal("latest appended", Assert.Single(result.Records).Title);
        Assert.Contains(result.Notices, notice => notice.Code == "record_unreadable");
        Assert.Contains(result.Notices, notice => notice.Code == "index_partial");
        Assert.Equal(before, File.ReadAllBytes(active));
        var all = await reader.ScanAsync(home.Root, true, CancellationToken.None);
        Assert.Equal(2, all.Records.Count);
        Assert.Single(all.Records, record => record.IsArchived);
    }

    [Fact]
    public async Task Missing_default_location_is_an_empty_result_not_a_new_directory()
    {
        using var home = new SyntheticHome();
        var missing = Path.Combine(home.Root, "not-created");
        var result = await new CodexAdapter().ScanAsync(missing, true, CancellationToken.None);
        Assert.Empty(result.Records);
        Assert.Contains(result.Notices, notice => notice.Code == "source_missing");
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public async Task Paginated_projection_avoids_duplicates_and_replaces_item_snapshots()
    {
        using var home = new SyntheticHome();
        home.Record("one", false, "paginated",
            Row("event_msg", new { type = "task_started", turn_id = "turn-1" }),
            Row("response_item", new { type = "message", role = "user", content = new[] { new { type = "input_text", text = "duplicate transport message" } } }),
            Completed(new { type = "UserMessage", id = "u1", content = new[] { new { type = "text", text = "hello" } } }),
            Completed(new { type = "AgentMessage", id = "a1", content = new[] { new { type = "Text", text = "draft" } } }),
            Completed(new { type = "Reasoning", id = "r1", raw_content = new[] { "not visible" } }),
            Completed(new { type = "AgentMessage", id = "a1", content = new[] { new { type = "Text", text = "final answer" } } }),
            Completed(new { type = "CommandExecution", id = "c1", command = "echo synthetic", aggregated_output = "synthetic" }));

        var preview = await ReadOnlyRecord(home);
        Assert.Equal(4, preview.Entries.Count);
        Assert.Equal(new[] { "hello", "final answer", "此记录未保存可显示的思考摘要。", "echo synthetic\n\nsynthetic" }, preview.Entries.Select(entry => entry.Text));
        Assert.DoesNotContain(preview.Entries, entry => entry.Text.Contains("not visible", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reasoning_uses_display_summaries_and_replaces_completed_snapshots_without_raw_content()
    {
        using var home = new SyntheticHome();
        home.Record("one", false, "paginated",
            Row("event_msg", new { type = "agent_reasoning", text = "duplicate legacy summary" }),
            Completed(new { type = "Reasoning", id = "r", summary_text = new[] { "draft" }, raw_content = new[] { "raw secret" } }),
            Completed(new { type = "Reasoning", id = "r", summary_text = new[] { "Check inputs", "Then validate the result" }, raw_content = new[] { "raw secret" } }),
            Row("event_msg", new { type = "agent_reasoning_raw_content", text = "raw event secret" }));
        var preview = await ReadOnlyRecord(home);
        var entry = Assert.Single(preview.Entries);
        Assert.Equal(RecordEntryKind.Reasoning, entry.Kind);
        Assert.Equal("Check inputs\nThen validate the result", entry.Text);
    }

    [Fact]
    public async Task Legacy_reasoning_summary_and_event_fallback_remain_visible_without_encrypted_payloads()
    {
        using var home = new SyntheticHome();
        home.Record("one", false, "legacy",
            Row("event_msg", new { type = "task_started", turn_id = "first" }),
            Row("event_msg", new { type = "agent_reasoning", text = "duplicate" }),
            Row("response_item", new { type = "reasoning", id = "r1", summary = new[] { new { type = "summary_text", text = "Stored summary" } }, encrypted_content = "encrypted secret" }),
            Row("event_msg", new { type = "task_started", turn_id = "second" }),
            Row("event_msg", new { type = "agent_reasoning", text = "Event-only summary" }),
            Row("event_msg", new { type = "task_started", turn_id = "third" }),
            Row("response_item", new { type = "reasoning", id = "r2", encrypted_content = "encrypted secret" }));
        var preview = await ReadOnlyRecord(home);
        Assert.Equal(new[] { "Stored summary", "Event-only summary", "此记录未保存可显示的思考摘要。" }, preview.Entries.Select(entry => entry.Text));
        Assert.All(preview.Entries, entry => Assert.Equal(RecordEntryKind.Reasoning, entry.Kind));
    }

    [Fact]
    public async Task Legacy_fallback_keeps_repeated_messages_and_skips_malformed_lines()
    {
        using var home = new SyntheticHome();
        var path = home.Record("one", false, "legacy",
            Row("event_msg", new { type = "task_started", turn_id = "turn-1" }),
            Row("event_msg", new { type = "user_message", message = "same" }),
            Row("response_item", new { type = "message", role = "user", content = new[] { new { type = "input_text", text = "same" } } }),
            Row("response_item", new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "repeated" } } }),
            "{malformed middle}\n",
            Row("response_item", new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = "repeated" } } }));
        File.AppendAllText(path, "{unfinished");
        var before = File.ReadAllBytes(path);
        using var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        var preview = await ReadOnlyRecord(home);
        Assert.Single(preview.Entries, entry => entry.Kind == RecordEntryKind.User);
        Assert.Equal(2, preview.Entries.Count(entry => entry.Text == "repeated"));
        Assert.Contains(preview.Notices, notice => notice.Code == "invalid_lines");
        Assert.True(preview.IsPartial);
        writer.Dispose();
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task File_references_distinguish_current_missing_embedded_and_remote_content()
    {
        using var home = new SyntheticHome();
        var existing = home.Write("workspace/answer.txt", "synthetic content");
        var workspace = Path.GetDirectoryName(existing)!;
        var missing = Path.Combine(workspace, "gone.png");
        home.Record("one", false, "paginated",
            Row("turn_context", new { turn_id = "turn-1", cwd = workspace }),
            Completed(new { type = "UserMessage", id = "u", content = new object[]
            {
                new { type = "local_image", path = missing },
                new { type = "image", url = "data:image/png;base64,AAAA" },
                new { type = "image", url = "https://example.invalid/image.png" },
                new { type = "local_image", path = @"\\server.invalid\share\never-access.png" },
                new { type = "text", text = "[answer](./answer.txt)" },
            } }),
            Completed(new { type = "FileChange", id = "f", changes = new Dictionary<string, object> { [existing] = new { type = "update", content = "patch" } } }));

        var preview = await ReadOnlyRecord(home);
        Assert.Contains(preview.Files, file => file.LocalPath == existing && file.Availability == FileAvailability.Present && file.Kind == FileReferenceKind.MessageLink);
        Assert.Contains(preview.Files, file => file.Kind == FileReferenceKind.ChangedFile && file.LocalPath == existing);
        Assert.Contains(preview.Files, file => file.LocalPath == missing && file.Availability == FileAvailability.Missing);
        Assert.Contains(preview.Files, file => file.Availability == FileAvailability.Embedded && !file.OriginalPath.Contains("AAAA", StringComparison.Ordinal));
        Assert.Equal(2, preview.Files.Count(file => file.Availability == FileAvailability.Remote && file.LocalPath is null));
    }

    [Theory]
    [InlineData("../auth.json")]
    [InlineData("sessions/../../auth.json")]
    [InlineData("auth.json")]
    public async Task A_locator_cannot_escape_the_rollout_directories(string relative)
    {
        using var home = new SyntheticHome();
        await Assert.ThrowsAsync<ArgumentException>(() => new CodexAdapter().ReadAsync(
            new("codex", home.Root, relative, "one"), CancellationToken.None));
    }

    [Fact]
    public async Task Replaced_record_identity_is_rejected()
    {
        using var home = new SyntheticHome();
        home.Record("one", false);
        var reader = new CodexAdapter();
        var record = Assert.Single((await reader.ScanAsync(home.Root, false, CancellationToken.None)).Records);
        File.WriteAllText(Path.Combine(home.Root, record.Locator.RelativePath), Row("session_meta", new { id = "other", cwd = home.Root }));
        await Assert.ThrowsAsync<IOException>(() => reader.ReadAsync(record.Locator, CancellationToken.None));
    }

    [Fact]
    public async Task Oversized_line_is_skipped_without_losing_following_messages()
    {
        using var home = new SyntheticHome();
        home.Record("one", false, "paginated",
            new string('x', 2 * 1024 * 1024 + 10) + "\n",
            Completed(new { type = "AgentMessage", id = "a", content = new[] { new { type = "Text", text = "after oversized line" } } }));
        var preview = await ReadOnlyRecord(home);
        Assert.Equal("after oversized line", Assert.Single(preview.Entries).Text);
        Assert.Contains(preview.Notices, notice => notice.Code == "invalid_lines");
        Assert.Contains(preview.Notices, notice => notice.Code == "preview_limit");
    }

    [Fact]
    public async Task Cancellation_is_observed_before_scanning()
    {
        using var home = new SyntheticHome();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new CodexAdapter().ScanAsync(home.Root, true, cancellation.Token));
    }

    private static async Task<RecordPreview> ReadOnlyRecord(SyntheticHome home)
    {
        var reader = new CodexAdapter();
        var record = Assert.Single((await reader.ScanAsync(home.Root, false, CancellationToken.None)).Records);
        return await reader.ReadAsync(record.Locator, CancellationToken.None);
    }
    private static string Line(object value) => JsonSerializer.Serialize(value) + "\n";
    private static string Row(string type, object payload) => Line(new { timestamp = "2026-12-02T00:00:00Z", type, payload });
    private static string Completed(object item) => Row("event_msg", new { type = "item_completed", turn_id = "turn-1", item });

    private sealed class SyntheticHome : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "AgentRecordBridge-tests-" + Guid.NewGuid().ToString("N"));
        public SyntheticHome() => Directory.CreateDirectory(Root);
        public string Write(string relative, string content)
        {
            var path = Path.GetFullPath(Path.Combine(Root, relative));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content, new UTF8Encoding(false));
            return path;
        }
        public string Record(string id, bool archived, string mode = "legacy", params string[] lines) =>
            Write($"{(archived ? "archived_sessions" : "sessions")}/2026/12/rollout-{id}.jsonl",
                Row("session_meta", new { id, cwd = Root, timestamp = "2026-12-01T00:00:00Z", cli_version = "synthetic", history_mode = mode }) + string.Concat(lines));
        public string Compress(string path, bool keepPlain = false)
        {
            using var compressor = new Compressor();
            File.WriteAllBytes(path + ".zst", compressor.Wrap(File.ReadAllBytes(path)).ToArray());
            if (!keepPlain) File.Delete(path);
            return path + ".zst";
        }
        public void Dispose()
        {
            var expectedParent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
            if (Path.GetDirectoryName(Path.GetFullPath(Root)) != expectedParent || !Path.GetFileName(Root).StartsWith("AgentRecordBridge-tests-", StringComparison.Ordinal))
                throw new InvalidOperationException("Refusing to delete outside the synthetic fixture directory.");
            Directory.Delete(Root, true);
        }
    }
}
