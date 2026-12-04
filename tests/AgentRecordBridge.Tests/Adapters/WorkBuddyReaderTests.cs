using System.Text;
using System.Text.Json;
using AgentRecordBridge.Adapters.WorkBuddy;
using AgentRecordBridge.Domain.Records;
using Microsoft.Data.Sqlite;

namespace AgentRecordBridge.Tests.Adapters;

public sealed class WorkBuddyReaderTests
{
    [Fact]
    public async Task Index_titles_win_deleted_sessions_and_nested_subagents_are_excluded_without_writing_sources()
    {
        using var home = new SyntheticHome();
        var path = home.Record("one", Row("ai-title", "one", new { aiTitle = "old body title" }));
        home.Record("deleted");
        home.Write("projects/example/one/subagents/child.jsonl", Row("session-meta", "child", new { meta = new { cwd = home.Root } }));
        home.CreateIndex(("one", "custom title", null), ("deleted", "deleted title", 1), ("missing", "missing body", null));
        var bodyBefore = File.ReadAllBytes(path);
        var indexBefore = File.ReadAllBytes(home.Database);
        var scan = await new WorkBuddyAdapter().ScanAsync(home.Root, true, CancellationToken.None);
        var record = Assert.Single(scan.Records);
        Assert.Equal("custom title", record.Title);
        Assert.Equal(home.Root, record.WorkingDirectory);
        Assert.Equal(2, scan.FilesExamined);
        Assert.Contains(scan.Notices, notice => notice.Code == "body_missing");
        Assert.Equal(bodyBefore, File.ReadAllBytes(path));
        Assert.Equal(indexBefore, File.ReadAllBytes(home.Database));
    }

    [Fact]
    public async Task Active_WAL_index_includes_recent_sessions_without_checkpointing()
    {
        using var home = new SyntheticHome();
        home.Record("one");
        home.Record("two");
        home.CreateIndex(("one", "first", null));
        using var writer = home.OpenIndex();
        using var command = writer.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; INSERT INTO sessions SELECT 'two',cwd,'second','recent WAL title',created_at,updated_at,NULL FROM sessions WHERE id='one';";
        command.ExecuteNonQuery();
        var before = ReadShared(home.Database);
        var walBefore = ReadShared(home.Database + "-wal");
        var scan = await new WorkBuddyAdapter().ScanAsync(home.Root, true, CancellationToken.None);
        Assert.Equal(2, scan.Records.Count);
        Assert.Contains(scan.Records, record => record.Title == "recent WAL title");
        Assert.DoesNotContain(scan.Notices, notice => notice.Code == "index_unreadable");
        Assert.Equal(before, ReadShared(home.Database));
        Assert.Equal(walBefore, ReadShared(home.Database + "-wal"));
    }

    [Fact]
    public async Task Cleanly_closed_WAL_database_remains_readable_without_creating_sidecars_on_Windows()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var home = new SyntheticHome();
        home.Record("one");
        home.CreateIndex(("one", "closed WAL title", null));
        using (var connection = home.OpenIndex())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA journal_mode=WAL";
            command.ExecuteNonQuery();
        }
        Assert.False(File.Exists(home.Database + "-wal"));
        var before = File.ReadAllBytes(home.Database);
        var scan = await new WorkBuddyAdapter().ScanAsync(home.Root, false, CancellationToken.None);
        Assert.Equal("closed WAL title", Assert.Single(scan.Records).Title);
        Assert.DoesNotContain(scan.Notices, notice => notice.Code == "index_unreadable");
        Assert.False(File.Exists(home.Database + "-wal"));
        Assert.False(File.Exists(home.Database + "-shm"));
        Assert.Equal(before, File.ReadAllBytes(home.Database));
    }

    [Fact]
    public async Task Incomplete_WAL_pair_is_not_ignored_or_repaired_in_the_source()
    {
        using var home = new SyntheticHome();
        home.Record("one", Row("custom-title", "one", new { customTitle = "body title" }));
        home.CreateIndex(("one", "stale database title", null));
        using (var connection = home.OpenIndex())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA journal_mode=WAL";
            command.ExecuteNonQuery();
        }
        File.WriteAllBytes(home.Database + "-wal", new byte[32]);
        var scan = await new WorkBuddyAdapter().ScanAsync(home.Root, false, CancellationToken.None);
        Assert.Equal("body title", Assert.Single(scan.Records).Title);
        Assert.Contains(scan.Notices, notice => notice.Code == "index_unreadable");
        Assert.False(File.Exists(home.Database + "-shm"));
        Assert.Equal(new byte[32], File.ReadAllBytes(home.Database + "-wal"));
    }

    [Fact]
    public async Task Missing_index_falls_back_to_body_metadata_without_creating_a_database()
    {
        using var home = new SyntheticHome();
        home.Record("one", Row("custom-title", "one", new { customTitle = "from body" }));
        var result = await new WorkBuddyAdapter().ScanAsync(home.Root, false, CancellationToken.None);
        Assert.Equal("from body", Assert.Single(result.Records).Title);
        Assert.Contains(result.Notices, notice => notice.Code == "index_missing");
        Assert.False(File.Exists(home.Database));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Corrupt_or_unknown_index_falls_back_with_a_notice(bool corrupt)
    {
        using var home = new SyntheticHome();
        home.Record("one");
        if (corrupt) File.WriteAllText(home.Database, new string('x', 50));
        else
        {
            using var connection = home.OpenIndex();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE unrelated(id TEXT)";
            command.ExecuteNonQuery();
        }
        var result = await new WorkBuddyAdapter().ScanAsync(home.Root, false, CancellationToken.None);
        Assert.Single(result.Records);
        Assert.Contains(result.Notices, notice => notice.Code == "index_unreadable");
    }

    [Fact]
    public async Task Messages_reasoning_and_tool_results_project_in_order_without_internal_payloads_or_reexecution()
    {
        using var home = new SyntheticHome();
        var path = home.Record("one",
            Row("message", "one", new { id = "u", role = "user", content = new[] { new { type = "input_text", text = "question" } } }),
            Row("reasoning", "one", new { id = "r", content = new[] { new { type = "input_text", text = "stored summary" } }, rawContent = "hidden raw text" }),
            Row("function_call", "one", new { id = "c", callId = "call", name = "PowerShell", arguments = JsonSerializer.Serialize(new { command = "echo synthetic" }) }),
            Row("function_call_result", "one", new { id = "o", callId = "call", name = "PowerShell", output = new { type = "text", text = "draft output" } }),
            Row("function_call_result", "one", new { id = "o", callId = "call", name = "PowerShell", output = new[] { new { type = "text", text = "final output" } } }),
            Row("message", "one", new { id = "internal", role = "system", content = "hidden instructions" }),
            Row("message", "one", new { id = "a", role = "assistant", content = new[] { new { type = "output_text", text = "answer" } } }));
        var before = File.ReadAllBytes(path);
        var preview = await Preview(home);
        Assert.Equal(new[] { RecordEntryKind.User, RecordEntryKind.Reasoning, RecordEntryKind.Tool, RecordEntryKind.Assistant }, preview.Entries.Select(entry => entry.Kind));
        Assert.Equal(new[] { "question", "stored summary", "echo synthetic\n\nfinal output", "answer" }, preview.Entries.Select(entry => entry.Text));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Empty_reasoning_is_explicit_and_malformed_lines_do_not_hide_following_messages()
    {
        using var home = new SyntheticHome();
        var path = home.Record("one", Row("reasoning", "one", new { id = "r", content = Array.Empty<object>(), rawContent = "never shown" }),
            "{invalid}\n", Row("message", "one", new { id = "a", role = "assistant", content = "after damage" }));
        File.AppendAllText(path, "{unfinished");
        var preview = await Preview(home);
        Assert.Equal(new[] { "此记录未保存可显示的思考摘要。", "after damage" }, preview.Entries.Select(entry => entry.Text));
        Assert.Contains(preview.Notices, notice => notice.Code == "invalid_lines");
        Assert.True(preview.IsPartial);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task User_context_envelopes_show_only_question_and_keep_attachments_and_raw_archive(bool escaped)
    {
        using var home = new SyntheticHome();
        var image = home.Write("blobs/synthetic.png", "synthetic image");
        var question = "合成问题：文件在哪？\n保留 <xml> & C:\\example 与 `</user_query>` 原文。";
        var prefix = "<system-reminder data-role=\"user-context\"><craft_mode>synthetic context</craft_mode></system-reminder>\n" +
            "<system-reminder data-role=\"additional-data\"><current_time>synthetic time</current_time></system-reminder>\n";
        var original = prefix + "<user_query>" + question + "</user_query>";
        if (escaped) original = prefix.Replace("<", "\\<").Replace("\n", "\\\n") + "\\<user_query>" + question + "\\</user_query>";
        var path = home.Record("one", Row("message", "one", new { id = "u", role = "user", content = new object[] {
            new { type = "input_text", text = original }, new { type = "image_blob_ref", blob_path = image } } }));
        var before = File.ReadAllBytes(path);
        var adapter = new WorkBuddyAdapter();
        var record = Assert.Single((await adapter.ScanAsync(home.Root, false, default)).Records);
        var preview = await adapter.ReadAsync(record.Locator, default);
        Assert.Equal(question + "\n[图片附件，见“文件引用”]", Assert.Single(preview.Entries).Text);
        Assert.Contains(preview.Files, f => f.LocalPath == image);
        var stage = Path.Combine(home.Root, "synthetic-stage");
        var capture = await adapter.CaptureAsync(record, stage, default);
        Assert.Equal(preview.Entries[0].Text, Assert.Single(capture.Entries).Text);
        Assert.Contains(capture.Sources, s => File.ReadAllBytes(s.SnapshotPath).SequenceEqual(before));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("示例：<user_query>question</user_query>")]
    [InlineData("<user_query>literal XML without producer context</user_query>")]
    [InlineData("```xml\n<system-reminder data-role=\"user-context\">example</system-reminder><user_query>literal code</user_query>\n```")]
    [InlineData("<system-reminder data-role=\"future-context\">unknown</system-reminder><user_query>question</user_query>")]
    [InlineData("<system-reminder data-role=\"user-context\">unfinished<user_query>question</user_query>")]
    [InlineData("<system-reminder data-role=\"user-context\">context</system-reminder><user_query>unfinished")]
    [InlineData("<system-reminder data-role=\"user-context\">context</system-reminder><user_query>question</user_query> trailing user text")]
    [InlineData("<system-reminder data-role=\"user-context\">context</system-reminder><user_query> </user_query>")]
    public async Task Unrecognized_or_quoted_markup_is_not_stripped(string original)
    {
        using var home = new SyntheticHome();
        home.Record("one", Row("message", "one", new { id = "u", role = "user", content = original }));
        Assert.Equal(original, Assert.Single((await Preview(home)).Entries).Text);
    }

    [Fact]
    public async Task Envelope_projection_applies_before_preview_clipping_and_only_to_user_text()
    {
        using var home = new SyntheticHome();
        var original = "<system-reminder data-role='user-context'>" + new string('x', 25000) +
            "</system-reminder>\n<user_query>visible question</user_query>";
        var quoted = "<system-reminder data-role='additional-data'>context</system-reminder><user_query>literal answer</user_query>";
        home.Record("one",
            Row("message", "one", new { id = "u", role = "user", content = original }),
            Row("message", "one", new { id = "a", role = "assistant", content = quoted }),
            Row("reasoning", "one", new { id = "r", content = quoted }),
            Row("function_call_result", "one", new { id = "t", callId = "t", name = "synthetic", output = quoted }));
        var preview = await Preview(home);
        Assert.Equal("visible question", preview.Entries[0].Text);
        Assert.All(preview.Entries.Skip(1), e => Assert.Equal(quoted, e.Text.Trim()));
        Assert.DoesNotContain(preview.Notices, n => n.Code == "preview_limit");
    }

    [Fact]
    public async Task Attachments_changed_files_and_owned_artifacts_are_discovered_without_reading_asset_bytes()
    {
        using var home = new SyntheticHome();
        var image = home.Write("blobs/image.png", "synthetic image bytes");
        var artifact = home.Write("workspace/result.txt", "synthetic artifact");
        home.Record("one",
            Row("message", "one", new { id = "u", role = "user", content = new[] { new { type = "image_blob_ref", blob_path = image } } }),
            Row("function_call", "one", new { id = "c", callId = "write", name = "Write", arguments = new { file_path = "workspace/missing.txt", content = "not written by the reader" } }),
            Row("message", "one", new { id = "a", role = "assistant", content = "[remote](https://example.invalid/a) [answer](workspace/result.txt)" }));
        home.Write("artifact-index/one.json", JsonSerializer.Serialize(new { version = 1, artifacts = new[]
        {
            new { uri = new Uri(artifact).AbsoluteUri, _meta = new { ownerConversationId = "one" } },
            new { uri = new Uri(Path.Combine(home.Root, "foreign.txt")).AbsoluteUri, _meta = new { ownerConversationId = "other" } },
        } }));
        home.Write("changes-index/one.json", JsonSerializer.Serialize(new { version = 2, changes = new[]
        { new { conversationId = "one", files = new[] { new { filePath = "workspace/changed.txt" } } } } }));
        var preview = await Preview(home);
        Assert.Contains(preview.Files, file => file.LocalPath == image && file.Kind == FileReferenceKind.Attachment && file.Availability == FileAvailability.Present);
        Assert.Contains(preview.Files, file => file.LocalPath == artifact && file.Kind == FileReferenceKind.ChangedFile);
        Assert.Contains(preview.Files, file => file.OriginalPath == "workspace/changed.txt" && file.Availability == FileAvailability.Missing);
        Assert.Contains(preview.Files, file => file.OriginalPath == "workspace/missing.txt" && file.Availability == FileAvailability.Missing);
        Assert.DoesNotContain(preview.Files, file => file.OriginalPath.Contains("foreign.txt", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(home.Root, "workspace/missing.txt")));
    }

    [Fact]
    public async Task Relative_file_references_in_a_network_workspace_remain_remote()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var home = new SyntheticHome();
        home.Record("one", Row("function_call", "one", new
        {
            id = "c", callId = "write", cwd = @"\\server.invalid\share", name = "Write",
            arguments = new { file_path = "never-open.txt", content = "synthetic" },
        }));
        var preview = await Preview(home);
        var reference = Assert.Single(preview.Files);
        Assert.Equal(FileAvailability.Remote, reference.Availability);
        Assert.Null(reference.LocalPath);
    }

    [Fact]
    public async Task Unknown_file_index_version_does_not_break_message_preview()
    {
        using var home = new SyntheticHome();
        home.Record("one", Row("message", "one", new { id = "a", role = "assistant", content = "answer" }));
        home.Write("artifact-index/one.json", "{\"artifacts\":[]}");
        var preview = await Preview(home);
        Assert.Equal("answer", Assert.Single(preview.Entries).Text);
        Assert.Contains(preview.Notices, notice => notice.Code == "file_index_unsupported");
        Assert.True(preview.IsPartial);
    }

    [Theory]
    [InlineData("auth.json")]
    [InlineData("projects/../../auth.json")]
    [InlineData("projects/example/one/subagents/one.jsonl")]
    public async Task Locator_cannot_escape_into_other_files_or_subagents(string relative)
    {
        using var home = new SyntheticHome();
        await Assert.ThrowsAsync<ArgumentException>(() => new WorkBuddyAdapter().ReadAsync(new("workbuddy", home.Root, relative, "one"), CancellationToken.None));
    }

    [Fact]
    public async Task Replaced_identity_and_newly_deleted_sessions_are_rejected()
    {
        using var home = new SyntheticHome();
        var path = home.Record("one");
        home.CreateIndex(("one", "title", null));
        var adapter = new WorkBuddyAdapter();
        var record = Assert.Single((await adapter.ScanAsync(home.Root, false, CancellationToken.None)).Records);
        using (var connection = home.OpenIndex())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE sessions SET deleted_at=1 WHERE id='one'";
            command.ExecuteNonQuery();
        }
        await Assert.ThrowsAsync<IOException>(() => adapter.ReadAsync(record.Locator, CancellationToken.None));
        File.WriteAllText(path, Row("session-meta", "other", new { meta = new { cwd = home.Root } }));
        await Assert.ThrowsAsync<InvalidDataException>(() => adapter.ReadAsync(record.Locator, CancellationToken.None));
    }

    [Fact]
    public async Task Cancellation_and_missing_home_do_not_create_a_store()
    {
        using var home = new SyntheticHome();
        var missing = Path.Combine(home.Root, "missing");
        var adapter = new WorkBuddyAdapter();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => adapter.ScanAsync(missing, false, cancel.Token));
        var result = await adapter.ScanAsync(missing, false, CancellationToken.None);
        Assert.Empty(result.Records);
        Assert.Contains(result.Notices, notice => notice.Code == "source_missing");
        Assert.False(Directory.Exists(missing));
    }

    private static async Task<RecordPreview> Preview(SyntheticHome home)
    {
        var adapter = new WorkBuddyAdapter();
        var record = Assert.Single((await adapter.ScanAsync(home.Root, false, CancellationToken.None)).Records);
        return await adapter.ReadAsync(record.Locator, CancellationToken.None);
    }

    private static string Row(string type, string sessionId, object fields)
    {
        var row = new Dictionary<string, object?> { ["type"] = type, ["sessionId"] = sessionId, ["timestamp"] = 1796169600000L };
        foreach (var field in JsonSerializer.SerializeToElement(fields).EnumerateObject()) row[field.Name] = field.Value.Clone();
        return JsonSerializer.Serialize(row) + "\n";
    }

    private static byte[] ReadShared(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    private sealed class SyntheticHome : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "AgentRecordBridge-workbuddy-tests-" + Guid.NewGuid().ToString("N"));
        public string Database => Path.Combine(Root, "workbuddy.db");
        public SyntheticHome() => Directory.CreateDirectory(Root);
        public string Write(string relative, string content)
        {
            var path = Path.GetFullPath(Path.Combine(Root, relative));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content, new UTF8Encoding(false));
            return path;
        }
        public string Record(string id, params string[] lines) => Write($"projects/example/{id}.jsonl",
            Row("session-meta", id, new { id = "meta", meta = new { cwd = Root } }) + string.Concat(lines));
        public SqliteConnection OpenIndex()
        {
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString());
            connection.Open();
            return connection;
        }
        public void CreateIndex(params (string Id, string Title, long? Deleted)[] records)
        {
            using var connection = OpenIndex();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE sessions(id TEXT PRIMARY KEY,cwd TEXT,title TEXT,custom_title TEXT,created_at INTEGER,updated_at INTEGER,deleted_at INTEGER)";
            command.ExecuteNonQuery();
            foreach (var record in records)
            {
                command.CommandText = "INSERT INTO sessions VALUES($id,$cwd,'generated title',$title,1796169600000,1796169600000,$deleted)";
                command.Parameters.Clear();
                command.Parameters.AddWithValue("$id", record.Id);
                command.Parameters.AddWithValue("$cwd", Root);
                command.Parameters.AddWithValue("$title", record.Title);
                command.Parameters.AddWithValue("$deleted", record.Deleted is { } deleted ? deleted : DBNull.Value);
                command.ExecuteNonQuery();
            }
        }
        public void Dispose()
        {
            var parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
            if (Path.GetDirectoryName(Path.GetFullPath(Root)) != parent || !Path.GetFileName(Root).StartsWith("AgentRecordBridge-workbuddy-tests-", StringComparison.Ordinal))
                throw new InvalidOperationException("Refusing to delete outside the synthetic fixture directory.");
            Directory.Delete(Root, true);
        }
    }
}
