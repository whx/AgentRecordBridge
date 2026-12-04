using AgentRecordBridge.Abstractions.Agents;
using AgentRecordBridge.Adapters.Codex;
using AgentRecordBridge.Adapters.Dsh;
using AgentRecordBridge.Adapters.WorkBuddy;
using AgentRecordBridge.Adapters.Antigravity;
using AgentRecordBridge.Application.Agents;
using AgentRecordBridge.Application.Records;
using AgentRecordBridge.Application.Transfer;
using AgentRecordBridge.Desktop.Features.Records;
using Microsoft.Extensions.DependencyInjection;

namespace AgentRecordBridge.Desktop.Composition;

/// <summary>The only desktop location that knows the concrete adapters.</summary>
public static class Bootstrapper
{
    public static ServiceProvider CreateServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAgentAdapter, CodexAdapter>();
        services.AddSingleton<IAgentAdapter, WorkBuddyAdapter>();
        services.AddSingleton<IAgentAdapter, AntigravityAdapter>();
        services.AddSingleton<IAgentAdapter, DshAdapter>();
        services.AddSingleton<AgentCatalog>();
        services.AddSingleton<RecordBrowser>();
        services.AddSingleton<RecordTransferService>();
        services.AddTransient<MainWindowViewModel>();
        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
    }
}
