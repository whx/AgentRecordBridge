using AgentRecordBridge.Desktop;
using AgentRecordBridge.Desktop.Composition;
using AgentRecordBridge.Desktop.Features.Records;
using AgentRecordBridge.Desktop.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;

[assembly: AvaloniaTestApplication(typeof(AgentRecordBridge.Tests.Desktop.TestAppBuilder))]

namespace AgentRecordBridge.Tests.Desktop;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

public sealed class DesktopTests
{
    [AvaloniaFact]
    public void Shell_loads_and_selection_updates_bound_details()
    {
        using var services = Bootstrapper.CreateServices();
        var model = services.GetRequiredService<MainWindowViewModel>();
        var window = new MainWindow { DataContext = model };

        try
        {
            window.Show();
            var list = window.FindControl<ListBox>("AgentList")!;
            list.SelectedItem = model.Agents.Single(agent => agent.Id == "workbuddy");
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("WorkBuddy", model.SelectedAgentName);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "WorkBuddy");
            var migrationButtons = window.GetVisualDescendants().OfType<Button>()
                .Where(button => button.Content is string text && (text == "导出所选记录" || text == "打开迁移包"))
                .ToArray();
            Assert.Equal(2, migrationButtons.Length);
            Assert.All(migrationButtons, button => Assert.True(button.IsEnabled));
        }
        finally
        {
            window.Close();
        }
    }
}
