using AgentRecordBridge.Application.Transfer;
using AgentRecordBridge.Domain.Records;
using AgentRecordBridge.Packaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AgentRecordBridge.Desktop.Features.Transfer;

public sealed class ExportFileChoice(FileReference file) : ObservableObject
{
    private bool _included = file.Availability == FileAvailability.Present;
    public FileReference File { get; } = file;
    public bool Included { get => _included; set => SetProperty(ref _included, value); }
    public bool CanInclude => File.Availability == FileAvailability.Present;
    public string Path => File.OriginalPath;
    public string Status => File.Availability switch {
        FileAvailability.Present => "当前磁盘快照（可取消勾选）", FileAvailability.Missing => "文件已缺失，只保留引用",
        FileAvailability.Remote => "远程引用，不自动下载", FileAvailability.Embedded => "原始记录保留内嵌内容，可提取附件另列",
        _ => "路径无法定位，只保留引用" };
}

public sealed class TransferViewModel : ObservableObject, IDisposable
{
    private readonly RecordTransferService _service;
    private readonly CancellationTokenSource _cancel = new();
    private ExportPreparation? _preparation;
    private AgentPackage? _package;
    private string _status = "准备中…", _summary = "", _details = "", _targetId, _targetRoot, _restoreRoot;
    private bool _busy, _ready, _completed;
    private IReadOnlyList<ExportFileChoice> _files = [];
    public bool IsExport { get; }
    public bool IsImport => !IsExport;
    public string Title => IsExport ? "导出记录和文件" : "导入迁移包";
    public string PrimaryText => IsExport ? "保存迁移包…" : "开始导入";
    public IReadOnlyList<string> Targets { get; }
    public IRelayCommand CancelCommand { get; }
    public bool IsBusy { get => _busy; private set { if (SetProperty(ref _busy, value)) { OnPropertyChanged(nameof(CanProceed)); OnPropertyChanged(nameof(CanEdit)); OnPropertyChanged(nameof(CanClose)); } } }
    public bool CanClose => !IsBusy;
    public bool CanProceed => _ready && !IsBusy && !_completed;
    public bool CanEdit => !IsBusy && !_completed;
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public string Details { get => _details; private set => SetProperty(ref _details, value); }
    public IReadOnlyList<ExportFileChoice> Files { get => _files; private set => SetProperty(ref _files, value); }
    public string TargetId { get => _targetId; set { if (SetProperty(ref _targetId, value)) TargetRoot = _service.DefaultRoot(value); } }
    public string TargetRoot { get => _targetRoot; set => SetProperty(ref _targetRoot, value); }
    public string RestoreRoot { get => _restoreRoot; set => SetProperty(ref _restoreRoot, value); }

    public TransferViewModel(RecordTransferService service, bool export)
    {
        _service = service;
        IsExport = export;
        Targets = service.Targets;
        _targetId = Targets.First();
        _targetRoot = service.DefaultRoot(_targetId);
        _restoreRoot = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "AgentRecordBridge", "Restored");
        CancelCommand = new RelayCommand(() => _cancel.Cancel());
    }

    public Task PrepareExportAsync(IReadOnlyList<RecordSummary> records) => Run(async () =>
    {
        _preparation = await _service.PrepareAsync(records, Progress(), _cancel.Token);
        Files = _preparation.Records.SelectMany(r => r.Files)
            .DistinctBy(f => f.LocalPath ?? f.OriginalPath).Select(f => new ExportFileChoice(f)).ToArray();
        Summary = $"{records.Count} 条会话 · {_preparation.Records.Sum(r => r.Entries.Count)} 条消息与历史事件 · {Files.Count} 个文件引用";
        Details = "包中包含完整原始记录、可阅读消息和勾选文件。文件是当前磁盘版本；已删除的文件无法凭记录恢复。不会打包整个项目或登录配置。\n" +
            string.Join("\n", _preparation.Records.SelectMany(r => r.Notices).Select(n => n.Message).Distinct());
        _ready = true;
        Status = "核对文件清单后保存。生成的 .agentpack 可直接复制到另一台电脑。";
    });

    public Task OpenAsync(string path) => Run(async () =>
    {
        _package = await Task.Run(() => AgentPackage.OpenAsync(path, _cancel.Token), _cancel.Token);
        var records = _package.Records;
        Summary = $"{records.Count} 条会话 · {records.Sum(r => r.Entries.Count)} 条历史事件 · {records.Sum(r => r.Assets.Count(a => a.Blob is not null))} 个随包文件";
        Details = string.Join("\n", records.Select(r => $"• {r.Title}（{r.AgentId}）")) +
            "\n\n所有文件校验通过。将创建新会话和独立恢复目录；同一恢复位置内重复导入相同内容会跳过。\n" +
            "导入支持的目标软件时，思考摘要和工具记录保留为原生思考项、历史工具卡片。附件列为恢复路径，原始记录另存 archive。\n" +
            "历史工具卡片保留原文，不重新执行，也不猜测参数和执行状态。用原包重新导入会创建新版会话，旧导入不会被覆盖。工程与运行环境不自动恢复。\n" +
            $"有 {records.Sum(r => r.Assets.Count(a => a.Blob is null))} 个引用未携带文件，详情保留在记录清单。\n" +
            "WorkBuddy 导入后需重启刷新；Antigravity 和 dsh 请先退出再导入，完成后重新打开；Codex 由本机 app-server 注册并读取验证。尚未验证发送新消息后的续聊行为。";
        _ready = true;
        Status = "选择目标软件和文件恢复位置，然后开始导入。";
    });

    public Task ExportAsync(string destination) => Run(async () =>
    {
        if (_preparation is null) throw new InvalidOperationException("尚未完成导出准备。");
        var included = Files.Where(f => f.Included && f.CanInclude && f.File.LocalPath is not null)
            .Select(f => f.File.LocalPath!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var progress = Progress();
        await Task.Run(() => AgentPackage.WriteAsync(_preparation.Records, included, destination, progress, _cancel.Token), _cancel.Token);
        _completed = true;
        Status = "导出完成：" + destination;
    });

    public Task ImportAsync() => Run(async () =>
    {
        if (_package is null) throw new InvalidOperationException("尚未打开迁移包。");
        var target = await _service.InspectTargetAsync(TargetId, TargetRoot, _cancel.Token);
        if (!target.CanImport) throw new IOException(target.Description);
        var progress = Progress();
        var receipts = await Task.Run(() => _service.ImportAsync(_package, TargetId, TargetRoot, RestoreRoot, progress, _cancel.Token), _cancel.Token);
        _completed = true;
        Status = $"处理完成，共 {receipts.Count} 条。";
        Details = string.Join("\n\n", receipts.Select(r => r.Message + "\n恢复位置：" + r.Workspace));
    });

    public void ReportError(string message) => Status = message;
    private IProgress<string> Progress() => new Progress<string>(value => Status = value);
    private async Task Run(Func<Task> action)
    {
        if (IsBusy) return;
        IsBusy = true;
        try { await action(); }
        catch (OperationCanceledException) { Status = "操作已取消。关闭后可重新开始。"; _ready = false; }
        catch (Exception ex) { Status = "未完成：" + ex.Message; if (_cancel.IsCancellationRequested) _ready = false; }
        finally { IsBusy = false; OnPropertyChanged(nameof(CanProceed)); }
    }
    public void Dispose() { _cancel.Cancel(); _preparation?.Dispose(); _package?.Dispose(); _cancel.Dispose(); }
}
