using AgentRecordBridge.Domain.Records;

namespace AgentRecordBridge.Abstractions.Records;

/// <summary>Pure source-owned projection for older packages, without reading a source installation.
/// Preserve identity, kinds and original archive data; normalize only recognized display wrappers.</summary>
public interface IRecordHistoryNormalizer
{
    RecordEntry NormalizeHistoryEntry(RecordEntry entry);
}
