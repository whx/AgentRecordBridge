using AgentRecordBridge.Application.Agents;
using AgentRecordBridge.Application.Records;
using AgentRecordBridge.Application.Transfer;
using AgentRecordBridge.Domain.Records;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AgentRecordBridge.Desktop.Features.Records;

public sealed class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly RecordBrowser _browser;
    private AgentCardViewModel? _selectedAgent;
    private RecordCardViewModel? _selectedRecord;
    private string _sourcePath = "", _searchText = "", _noticeText = "", _scanNotices = "";
    private string _statusText = "准备自动检测本机记录…";
    private bool _includeArchived = true, _isBusy, _initialized, _disposed;
    private int _scanVersion, _readVersion, _recordLimit = 50, _entryLimit = 50;
    private CancellationTokenSource? _scanCancellation, _readCancellation;
    private IReadOnlyList<RecordCardViewModel> _allRecords = [], _visibleRecords = [];
    private IReadOnlyList<EntryViewModel> _allEntries = [], _visibleEntries = [];
    private IReadOnlyList<FileReferenceViewModel> _files = [];
    public IReadOnlyList<AgentCardViewModel> Agents { get; }
    public IAsyncRelayCommand RefreshCommand { get; }
    public IRelayCommand CancelCommand { get; }
    public IRelayCommand MoreRecordsCommand { get; }
    public IRelayCommand MoreEntriesCommand { get; }
    public Task CurrentScan { get; private set; } = Task.CompletedTask;
    public Task CurrentRead { get; private set; } = Task.CompletedTask;
    public RecordTransferService? Transfers { get; }
    public IRelayCommand SelectVisibleRecordsCommand { get; }
    public IRelayCommand ClearRecordSelectionCommand { get; }
    public IReadOnlyList<RecordSummary> RecordsForExport()
    {
        var selected = _allRecords.Where(record => record.IsChecked).Select(record => record.Record).ToArray();
        return selected.Length > 0 ? selected : SelectedRecord is null ? [] : [SelectedRecord.Record];
    }

    public AgentCardViewModel? SelectedAgent
    {
        get => _selectedAgent;
        set
        {
            if (!SetProperty(ref _selectedAgent, value)) return;
            Reset();
            _sourcePath = value is null ? "" : _browser.DefaultSourcePath(value.Id);
            OnPropertyChanged(nameof(SourcePath));
            OnPropertyChanged(nameof(SelectedAgentName));
            OnPropertyChanged(nameof(SelectedAgentDescription));
            OnPropertyChanged(nameof(CanRead));
            OnPropertyChanged(nameof(CanIncludeArchived));
            OnPropertyChanged(nameof(SourcePathHint));
            RefreshCommand.NotifyCanExecuteChanged();
            StatusText = CanRead ? "准备自动扫描…" : "这个来源尚未接入，稍后支持。";
            if (_initialized && CanRead) CurrentScan = ScanAsync();
        }
    }

    public string SelectedAgentName => SelectedAgent?.Name ?? "选择来源";
    public string SelectedAgentDescription => SelectedAgent?.Description ?? "";
    public bool CanRead => SelectedAgent is not null && _browser.CanRead(SelectedAgent.Id);
    public bool CanIncludeArchived => SelectedAgent?.SupportsArchives == true;
    public string SourcePathHint => CanRead ? $"已自动定位 {SelectedAgentName} 数据目录。仅在数据放在其他位置时修改，然后点击刷新。" : "此来源尚未接入记录读取。";
    public string SourcePath
    {
        get => _sourcePath;
        set { if (SetProperty(ref _sourcePath, value)) { Reset(); StatusText = "数据目录已修改，点击刷新读取。"; } }
    }
    public bool IncludeArchived
    {
        get => _includeArchived;
        set { if (SetProperty(ref _includeArchived, value) && _initialized && CanRead) CurrentScan = ScanAsync(); }
    }
    public string SearchText
    {
        get => _searchText;
        set { if (SetProperty(ref _searchText, value)) { _recordLimit = 50; FilterRecords(); } }
    }
    public bool IsBusy
    {
        get => _isBusy;
        private set { if (SetProperty(ref _isBusy, value)) { RefreshCommand.NotifyCanExecuteChanged(); CancelCommand.NotifyCanExecuteChanged(); } }
    }
    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }
    public string NoticeText { get => _noticeText; private set => SetProperty(ref _noticeText, value); }
    public IReadOnlyList<RecordCardViewModel> VisibleRecords { get => _visibleRecords; private set => SetProperty(ref _visibleRecords, value); }
    public IReadOnlyList<EntryViewModel> VisibleEntries { get => _visibleEntries; private set => SetProperty(ref _visibleEntries, value); }
    public IReadOnlyList<FileReferenceViewModel> Files { get => _files; private set => SetProperty(ref _files, value); }
    public string RecordsHeading => $"会话（{_allRecords.Count}）";
    public string RecordListProgress => $"已显示 {VisibleRecords.Count} / {MatchingRecords().Count()} 条";
    public string EntriesHeading => $"消息与工具（{_allEntries.Count}）";
    public string FilesHeading => $"文件引用（{Files.Count}）";
    public string SelectedTitle => SelectedRecord?.Title ?? "会话预览";
    public string SelectedDirectory => SelectedRecord?.Directory ?? "扫描完成后，选择一条会话即可查看。";
    public string SelectedMetadata => SelectedRecord?.Metadata ?? "";
    public RecordCardViewModel? SelectedRecord
    {
        get => _selectedRecord;
        set
        {
            if (!SetProperty(ref _selectedRecord, value)) return;
            OnPropertyChanged(nameof(SelectedTitle)); OnPropertyChanged(nameof(SelectedDirectory)); OnPropertyChanged(nameof(SelectedMetadata));
            CurrentRead = ReadSelectedAsync(value);
        }
    }

    public MainWindowViewModel(AgentCatalog catalog, RecordBrowser browser, RecordTransferService? transfers = null)
    {
        _browser = browser;
        Transfers = transfers;
        SelectVisibleRecordsCommand = new RelayCommand(() => { foreach (var record in VisibleRecords) record.IsChecked = true; });
        ClearRecordSelectionCommand = new RelayCommand(() => { foreach (var record in _allRecords) record.IsChecked = false; });
        Agents = catalog.Agents.Select(agent => new AgentCardViewModel(agent)).ToArray();
        RefreshCommand = new AsyncRelayCommand(() => CurrentScan = ScanAsync(), () => CanRead && !IsBusy);
        CancelCommand = new RelayCommand(Cancel, () => IsBusy);
        MoreRecordsCommand = new RelayCommand(() => { _recordLimit += 50; FilterRecords(); }, () => MatchingRecords().Count() > _recordLimit);
        MoreEntriesCommand = new RelayCommand(() => { _entryLimit += 50; ShowEntries(); }, () => _allEntries.Count > _entryLimit);
        SelectedAgent = Agents.FirstOrDefault();
    }

    /// <summary>Called by the real desktop lifetime, not constructors or headless test windows.</summary>
    public Task InitializeAsync()
    {
        if (_initialized || _disposed) return CurrentScan;
        _initialized = true;
        return CurrentScan = CanRead ? ScanAsync() : Task.CompletedTask;
    }

    private async Task ScanAsync()
    {
        if (!CanRead || _disposed) return;
        Reset();
        var version = _scanVersion;
        var source = SourcePath;
        var agent = SelectedAgent!.Id;
        using var cancellation = new CancellationTokenSource();
        _scanCancellation = cancellation;
        IsBusy = true;
        StatusText = $"正在自动读取 {SelectedAgentName} 会话…";
        try
        {
            var result = await _browser.ScanAsync(agent, source, IncludeArchived, cancellation.Token);
            if (version != _scanVersion || _disposed) return;
            if (cancellation.IsCancellationRequested) { StatusText = "扫描已取消。"; return; }
            _allRecords = result.Records.Select(record => new RecordCardViewModel(record)).ToArray();
            _scanNotices = string.Join("\n", result.Notices.Take(8).Select(notice => notice.Message));
            NoticeText = _scanNotices;
            OnPropertyChanged(nameof(RecordsHeading));
            FilterRecords();
            StatusText = _allRecords.Count == 0 ? "未找到可读取的会话。" : $"已读取 {_allRecords.Count} 条会话，按最近更新排序。";
            IsBusy = false;
            SelectedRecord = VisibleRecords.FirstOrDefault();
        }
        catch (OperationCanceledException) { if (version == _scanVersion) StatusText = "扫描已取消。"; }
        catch (Exception ex) { if (version == _scanVersion) StatusText = "无法扫描：" + ex.Message; }
        finally
        {
            if (version == _scanVersion) { _scanCancellation = null; if (_readCancellation is null) IsBusy = false; }
        }
    }

    private async Task ReadSelectedAsync(RecordCardViewModel? record)
    {
        _readCancellation?.Cancel();
        _readCancellation = null;
        var version = ++_readVersion;
        ClearPreview();
        if (record is null || _disposed) { if (_scanCancellation is null) IsBusy = false; return; }
        using var cancellation = new CancellationTokenSource();
        _readCancellation = cancellation;
        IsBusy = true;
        StatusText = "正在读取选中的会话…";
        try
        {
            var preview = await _browser.ReadAsync(record.Record.Locator, cancellation.Token);
            if (version != _readVersion || _disposed) return;
            if (cancellation.IsCancellationRequested) { StatusText = "读取已取消。"; return; }
            _allEntries = preview.Entries.Select(entry => new EntryViewModel(entry)).ToArray();
            Files = preview.Files.Select(file => new FileReferenceViewModel(file)).ToArray();
            ShowEntries();
            OnPropertyChanged(nameof(FilesHeading));
            NoticeText = string.Join("\n", new[] { _scanNotices }.Concat(preview.Notices.Take(8).Select(notice => notice.Message)).Where(text => text.Length > 0));
            StatusText = $"已加载 {_allEntries.Count} 条消息与工具记录、{Files.Count} 个文件引用" + (preview.IsPartial ? "（部分内容未展示）。" : "。");
        }
        catch (OperationCanceledException) { if (version == _readVersion) StatusText = "读取已取消。"; }
        catch (Exception ex) { if (version == _readVersion) StatusText = "无法读取：" + ex.Message; }
        finally { if (version == _readVersion) { _readCancellation = null; if (_scanCancellation is null) IsBusy = false; } }
    }

    private IEnumerable<RecordCardViewModel> MatchingRecords() => _allRecords.Where(record =>
        string.IsNullOrWhiteSpace(SearchText) || record.Title.Contains(SearchText, StringComparison.OrdinalIgnoreCase) ||
        record.Directory.Contains(SearchText, StringComparison.OrdinalIgnoreCase) || record.Record.Locator.NativeId.Contains(SearchText, StringComparison.OrdinalIgnoreCase));

    private void FilterRecords()
    {
        VisibleRecords = MatchingRecords().Take(_recordLimit).ToArray();
        OnPropertyChanged(nameof(RecordListProgress));
        MoreRecordsCommand.NotifyCanExecuteChanged();
        if (SelectedRecord is not null && !VisibleRecords.Contains(SelectedRecord)) SelectedRecord = null;
    }

    private void ShowEntries()
    {
        VisibleEntries = _allEntries.Take(_entryLimit).ToArray();
        OnPropertyChanged(nameof(EntriesHeading)); MoreEntriesCommand.NotifyCanExecuteChanged();
    }

    private void ClearPreview()
    {
        _allEntries = []; _entryLimit = 50; Files = []; ShowEntries();
        OnPropertyChanged(nameof(FilesHeading)); NoticeText = _scanNotices;
    }

    private void Reset()
    {
        _scanVersion++; _readVersion++;
        _scanCancellation?.Cancel(); _readCancellation?.Cancel();
        _scanCancellation = null; _readCancellation = null;
        _allRecords = []; _recordLimit = 50; _scanNotices = "";
        SelectedRecord = null; VisibleRecords = []; ClearPreview();
        OnPropertyChanged(nameof(RecordListProgress));
        OnPropertyChanged(nameof(RecordsHeading)); MoreRecordsCommand.NotifyCanExecuteChanged(); IsBusy = false;
    }

    private void Cancel() { _scanCancellation?.Cancel(); _readCancellation?.Cancel(); }
    public void Dispose() { _disposed = true; Reset(); }
}
