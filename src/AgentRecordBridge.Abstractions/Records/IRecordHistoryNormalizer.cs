using AgentRecordBridge.Domain.Records;

namespace AgentRecordBridge.Abstractions.Records;

/// <summary>Pure source-owned projection for older packages, without reading a source installation.
/// Preserve identity, kinds and original archive data. Normalize recognized display wrappers;
/// return null only for a known placeholder with no display content.</summary>
public interface IRecordHistoryNormalizer
{
    RecordEntry? NormalizeHistoryEntry(RecordEntry entry);
}
