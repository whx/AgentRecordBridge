using AgentRecordBridge.Desktop.Features.Transfer;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace AgentRecordBridge.Desktop.Views;

public partial class TransferWindow : Window
{
    public TransferWindow()
    {
        InitializeComponent();
        Closing += (_, args) => { if (DataContext is TransferViewModel { IsBusy: true }) args.Cancel = true; };
        Closed += (_, _) => (DataContext as IDisposable)?.Dispose();
    }
    private void CloseClicked(object? sender, RoutedEventArgs e) => Close();
    private async void BrowseClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TransferViewModel model) return;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = "选择文件恢复目录", AllowMultiple = false });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path) model.RestoreRoot = path;
        }
        catch (Exception ex) { model.ReportError(ex.Message); }
    }
    private async void ProceedClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TransferViewModel model || !model.CanProceed) return;
        try
        {
            if (!model.IsExport) { await model.ImportAsync(); return; }
            var file = await StorageProvider.SaveFilePickerAsync(new() {
                Title = "保存离线迁移包", SuggestedFileName = "records-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".agentpack",
                DefaultExtension = "agentpack", ShowOverwritePrompt = true,
                FileTypeChoices = [new FilePickerFileType("AgentRecordBridge 迁移包") { Patterns = ["*.agentpack"] }] });
            if (file?.TryGetLocalPath() is { } path) await model.ExportAsync(path);
        }
        catch (Exception ex) { model.ReportError(ex.Message); }
    }
}
