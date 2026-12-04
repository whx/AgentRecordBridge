using AgentRecordBridge.Domain.Records;
using AgentRecordBridge.Domain.Transfer;

namespace AgentRecordBridge.Abstractions.Records;

public interface IRecordTransferAdapter : IAgentRecordReader
{
    Task<RecordCapture> CaptureAsync(RecordSummary record, string stagingDirectory, CancellationToken cancellationToken);
    /// <summary>Declare the selected writer's typed-history capabilities. Distinguish exact-version
    /// native verification from schema-based compatibility in the target description.</summary>
    Task<ImportTarget> InspectTargetAsync(string root, CancellationToken cancellationToken);
    /// <summary>Preserve reasoning/tool kinds, order and body in closed native items; never execute history.</summary>
    Task<NativeImportResult> ImportAsync(NativeImportRequest request, CancellationToken cancellationToken);
}
