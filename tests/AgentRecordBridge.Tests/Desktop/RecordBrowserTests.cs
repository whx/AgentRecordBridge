using AgentRecordBridge.Abstractions.Records;
using AgentRecordBridge.Application.Agents;
using AgentRecordBridge.Application.Records;
using AgentRecordBridge.Desktop.Features.Records;
using AgentRecordBridge.Desktop.Views;
using AgentRecordBridge.Domain.Agents;
using AgentRecordBridge.Domain.Records;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AgentRecordBridge.Tests.Desktop;

public sealed class RecordBrowserTests
{
    [AvaloniaFact]
    public async Task Switching_to_WorkBuddy_scans_automatically_and_uses_its_source_and_capabilities()
    {
        var codex = new FakeReader { Capabilities = AgentCapabilities.ReadRecords | AgentCapabilities.ReadArchivedRecords };
        var workbuddy = new FakeReader { Id = "workbuddy", DisplayName = "WorkBuddy" };
        using var model = new MainWindowViewModel(new AgentCatalog([codex, workbuddy]), new RecordBrowser([codex, workbuddy]));
        await model.InitializeAsync();
        await model.CurrentRead;
        Assert.True(model.CanIncludeArchived);
        model.SelectedAgent = model.Agents.Single(agent => agent.Id == "workbuddy");
        await model.CurrentScan;
        await model.CurrentRead;
        Assert.Equal(1, workbuddy.Scans);
        Assert.True(model.CanRead);
        Assert.False(model.CanIncludeArchived);
        Assert.Equal("WorkBuddy", model.SelectedAgentName);
        Assert.Equal(workbuddy.GetDefaultSourcePath(), model.SourcePath);
        Assert.Contains("WorkBuddy", model.SourcePathHint);
        Assert.Single(model.VisibleEntries);
    }

    [AvaloniaFact]
    public async Task Activity_details_start_collapsed_expand_independently_and_survive_loading_more_messages()
    {
        RecordEntry[] entries = [
            new("u", RecordEntryKind.User, null, "你", "visible question", 1),
            new("r", RecordEntryKind.Reasoning, null, "思考", "stored reasoning summary", 2),
            new("t", RecordEntryKind.Tool, null, "执行命令", "echo synthetic\ncommand output", 3),
            .. Enumerable.Range(4, 49).Select(index => new RecordEntry(index.ToString(), RecordEntryKind.Assistant, null, "Codex", "visible answer", index)),
        ];
        var reader = new FakeReader { Preview = _ => Task.FromResult(new RecordPreview(entries, [], [], 0, false)) };
        using var model = Model(reader);
        var window = new MainWindow { DataContext = model };
        try
        {
            window.Show();
            await model.InitializeAsync();
            await model.CurrentRead;
            Dispatcher.UIThread.RunJobs();
            var reasoning = model.VisibleEntries[1];
            var command = model.VisibleEntries[2];
            Assert.True(model.VisibleEntries[0].IsMessage);
            Assert.All(model.VisibleEntries.Where(entry => entry.IsCollapsible), entry => Assert.False(entry.IsExpanded));
            var expanders = window.GetVisualDescendants().OfType<Expander>().Where(control => control.IsVisible).ToArray();
            var reasoningControl = Assert.Single(expanders, control => ReferenceEquals(control.DataContext, reasoning));
            var commandControl = Assert.Single(expanders, control => ReferenceEquals(control.DataContext, command));
            Assert.False(reasoningControl.IsExpanded);
            Assert.False(commandControl.IsExpanded);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<SelectableTextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == "stored reasoning summary");

            reasoningControl.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(reasoning.IsExpanded);
            Assert.False(command.IsExpanded);
            Assert.Contains(window.GetVisualDescendants().OfType<SelectableTextBlock>(),
                text => text.IsEffectivelyVisible && text.Text == "stored reasoning summary");
            model.MoreEntriesCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(52, model.VisibleEntries.Count);
            Assert.Same(reasoning, model.VisibleEntries[1]);
            Assert.True(reasoning.IsExpanded);
            Assert.False(command.IsExpanded);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task More_than_fifty_records_remain_available_and_the_visible_count_is_explicit()
    {
        var records = Enumerable.Range(1, 55).Select(index => new RecordSummary(
            new("codex", "synthetic", $"sessions/{index}.jsonl", index.ToString()), "record " + index,
            "synthetic", null, DateTimeOffset.UnixEpoch, false, "synthetic", 0)).ToArray();
        var reader = new FakeReader { Scan = () => Task.FromResult(new RecordScanResult(records, [], records.Length)) };
        using var model = Model(reader);
        await model.InitializeAsync();
        await model.CurrentRead;
        Assert.Equal(50, model.VisibleRecords.Count);
        Assert.Equal("会话（55）", model.RecordsHeading);
        Assert.Equal("已显示 50 / 55 条", model.RecordListProgress);
        Assert.True(model.MoreRecordsCommand.CanExecute(null));
        model.MoreRecordsCommand.Execute(null);
        Assert.Equal(55, model.VisibleRecords.Count);
        Assert.False(model.MoreRecordsCommand.CanExecute(null));
        Assert.Equal("已显示 55 / 55 条", model.RecordListProgress);
    }

    [AvaloniaFact]
    public async Task Startup_automatically_scans_once_and_opens_the_first_record()
    {
        var reader = new FakeReader();
        using var model = Model(reader);
        Assert.Equal(0, reader.Scans);
        Assert.Equal(reader.GetDefaultSourcePath(), model.SourcePath);
        var window = new MainWindow { DataContext = model };
        try
        {
            window.Show();
            await model.InitializeAsync();
            await model.CurrentRead;
            await model.InitializeAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, reader.Scans);
            Assert.Equal("a", model.SelectedRecord!.Record.Locator.NativeId);
            Assert.Single(model.VisibleEntries);
            Assert.Contains(window.GetVisualDescendants().OfType<SelectableTextBlock>(), text => text.Text == "message a");
            Assert.False(model.IsBusy);
            model.SearchText = "no-match";
            Assert.Empty(model.VisibleRecords);
            Assert.Empty(model.VisibleEntries);
            model.SearchText = "";
            model.SelectedRecord = model.VisibleRecords[0];
            await model.CurrentRead;
            Assert.Equal("message a", Assert.Single(model.VisibleEntries).Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task A_slow_previous_selection_cannot_replace_the_current_preview()
    {
        var first = new TaskCompletionSource<RecordPreview>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<RecordPreview>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new FakeReader { Preview = locator => locator.NativeId == "a" ? first.Task : second.Task };
        using var model = Model(reader);
        await model.InitializeAsync();
        var oldRead = model.CurrentRead;
        model.SelectedRecord = model.VisibleRecords[1];
        var currentRead = model.CurrentRead;
        second.SetResult(Preview("second"));
        await currentRead;
        first.SetResult(Preview("stale first"));
        await oldRead;
        Assert.Equal("second", Assert.Single(model.VisibleEntries).Text);
        Assert.False(model.IsBusy);
    }

    [AvaloniaFact]
    public async Task Changing_the_source_discards_a_late_scan_and_clears_the_busy_state()
    {
        var pending = new TaskCompletionSource<RecordScanResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new FakeReader { Scan = () => pending.Task };
        using var model = Model(reader);
        var scan = model.InitializeAsync();
        model.SourcePath = "different synthetic source";
        pending.SetResult(Results());
        await scan;
        Assert.Empty(model.VisibleRecords);
        Assert.Null(model.SelectedRecord);
        Assert.False(model.IsBusy);
    }

    [AvaloniaFact]
    public async Task Checked_records_survive_filtering_and_override_current_preview_for_export()
    {
        using var model = Model(new FakeReader());
        await model.InitializeAsync();
        await model.CurrentRead;
        Assert.Equal("a", Assert.Single(model.RecordsForExport()).Locator.NativeId);
        model.VisibleRecords[1].IsChecked = true;
        model.SearchText = "Synthetic a";
        Assert.Equal("b", Assert.Single(model.RecordsForExport()).Locator.NativeId);
        model.ClearRecordSelectionCommand.Execute(null);
        Assert.Equal("a", Assert.Single(model.RecordsForExport()).Locator.NativeId);
        model.SearchText = "";
        model.SelectVisibleRecordsCommand.Execute(null);
        Assert.Equal(2, model.RecordsForExport().Count);
        model.SourcePath = "different synthetic source";
        Assert.Empty(model.RecordsForExport());
    }

    private static MainWindowViewModel Model(FakeReader reader) => new(new AgentCatalog([reader]), new RecordBrowser([reader]));
    private static RecordPreview Preview(string message) => new(
        [new("1", RecordEntryKind.Assistant, null, "Codex", message, 1)], [], [], 0, false);
    private static RecordScanResult Results() => new(
        new[] { "a", "b" }.Select(id => new RecordSummary(new("codex", "synthetic", $"sessions/{id}.jsonl", id),
            "Synthetic " + id, "synthetic workspace", null, DateTimeOffset.UnixEpoch, false, "synthetic", 100)).ToArray(), [], 2);

    private sealed class FakeReader : IAgentRecordReader
    {
        public string Id { get; init; } = "codex";
        public string DisplayName { get; init; } = "Codex";
        public AgentCapabilities Capabilities { get; init; } = AgentCapabilities.ReadRecords;
        public AgentDescriptor Descriptor => new(Id, DisplayName, "Synthetic", Capabilities, AdapterMaturity.Experimental);
        public int Scans { get; private set; }
        public Func<Task<RecordScanResult>> Scan { get; init; } = () => Task.FromResult(Results());
        public Func<RecordLocator, Task<RecordPreview>> Preview { get; init; } = locator => Task.FromResult(RecordBrowserTests.Preview("message " + locator.NativeId));
        public string GetDefaultSourcePath() => Id + " synthetic source (never touches disk)";
        public async Task<RecordScanResult> ScanAsync(string sourceRoot, bool includeArchived, CancellationToken cancellationToken)
        {
            Scans++;
            var result = await Scan();
            return result with { Records = result.Records.Select(record => record with { Locator = record.Locator with { AgentId = Id } }).ToArray() };
        }
        public Task<RecordPreview> ReadAsync(RecordLocator locator, CancellationToken cancellationToken) => Preview(locator);
    }
}
