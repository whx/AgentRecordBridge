using AgentRecordBridge.Domain.Agents;

namespace AgentRecordBridge.Desktop.Features.Records;

public sealed class AgentCardViewModel(AgentDescriptor descriptor)
{
    public string Id => descriptor.Id;
    public string Name => descriptor.DisplayName;
    public string Description => descriptor.Description;
    public bool SupportsArchives => descriptor.Capabilities.HasFlag(AgentCapabilities.ReadArchivedRecords);
    public string StatusText => descriptor.Maturity switch
    {
        AdapterMaturity.Planned => "待接入",
        AdapterMaturity.Experimental => "实验性",
        AdapterMaturity.Verified => "已验证版本",
        _ => "未知状态",
    };
}
