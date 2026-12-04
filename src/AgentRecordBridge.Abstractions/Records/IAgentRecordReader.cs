using AgentRecordBridge.Abstractions.Agents;
using AgentRecordBridge.Domain.Records;

namespace AgentRecordBridge.Abstractions.Records;

/// <summary>Opt-in read capability; constructing a reader must not scan a user's machine.</summary>
public interface IAgentRecordReader : IAgentAdapter
{
    string GetDefaultSourcePath();
    Task<RecordScanResult> ScanAsync(string sourceRoot, bool includeArchived, CancellationToken cancellationToken);
    Task<RecordPreview> ReadAsync(RecordLocator locator, CancellationToken cancellationToken);
}
