namespace AgentRecordBridge.Domain.Agents;

/// <summary>Describes an adapter, not an installation discovered on this computer.</summary>
public sealed record AgentDescriptor(
    string Id,
    string DisplayName,
    string Description,
    AgentCapabilities Capabilities,
    AdapterMaturity Maturity);

[Flags]
public enum AgentCapabilities
{
    None = 0,
    ReadRecords = 1,
    ReadAssets = 2,
    ImportRecords = 4,
    ReadFileReferences = 8,
    ReadArchivedRecords = 16,
    ExportRecords = 32,
}

public enum AdapterMaturity
{
    Planned,
    Experimental,
    Verified,
}
