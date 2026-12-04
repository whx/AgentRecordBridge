using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using AgentRecordBridge.Desktop.Features.Records;
using AgentRecordBridge.Desktop.Features.Transfer;

namespace AgentRecordBridge.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();
    private async void ExportClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { Transfers: { } service } model) return;
        var transfer = new TransferViewModel(service, export: true);
        var window = new TransferWindow { DataContext = transfer };
        window.Opened += async (_, _) => await transfer.PrepareExportAsync(model.RecordsForExport());
        await window.ShowDialog(this);
    }
    private async void ImportClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { Transfers: { } service }) return;
        var transfer = new TransferViewModel(service, export: false);
        var window = new TransferWindow { DataContext = transfer };
        window.Opened += async (_, _) =>
        {
            try
            {
                var files = await window.StorageProvider.OpenFilePickerAsync(new() { Title = "打开迁移包", AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType("AgentRecordBridge 迁移包") { Patterns = ["*.agentpack"] }] });
                if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) await transfer.OpenAsync(path);
                else window.Close();
            }
            catch (Exception ex) { transfer.ReportError(ex.Message); }
        };
        await window.ShowDialog(this);
    }
}
