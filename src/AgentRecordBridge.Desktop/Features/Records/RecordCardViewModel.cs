using AgentRecordBridge.Domain.Records;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AgentRecordBridge.Desktop.Features.Records;

public sealed class RecordCardViewModel(RecordSummary record) : ObservableObject
{
    private bool _isChecked;
    public bool IsChecked { get => _isChecked; set => SetProperty(ref _isChecked, value); }
    public RecordSummary Record { get; } = record;
    public string Title => Record.Title;
    public string Directory => Record.WorkingDirectory;
    public string UpdatedText => Record.UpdatedAt.ToLocalTime().ToString("MM-dd HH:mm") + (Record.IsArchived ? " · 已归档" : "");
    public string Metadata => $"{Record.ProducerVersion}  ·  {Record.SourceBytes / 1024d:N0} KB  ·  {Record.Locator.NativeId}";
}
