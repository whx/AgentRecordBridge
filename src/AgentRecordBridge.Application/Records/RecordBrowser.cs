using AgentRecordBridge.Abstractions.Agents;
using AgentRecordBridge.Abstractions.Records;
using AgentRecordBridge.Domain.Records;

namespace AgentRecordBridge.Application.Records;

public sealed class RecordBrowser(IEnumerable<IAgentAdapter> adapters)
{
    private readonly IReadOnlyDictionary<string, IAgentRecordReader> _readers = adapters
        .OfType<IAgentRecordReader>()
        .ToDictionary(reader => reader.Descriptor.Id, StringComparer.OrdinalIgnoreCase);

    public bool CanRead(string agentId) => _readers.ContainsKey(agentId);
    public string DefaultSourcePath(string agentId) =>
        _readers.TryGetValue(agentId, out var reader) ? reader.GetDefaultSourcePath() : "";

    public Task<RecordScanResult> ScanAsync(string agentId, string sourceRoot, bool includeArchived, CancellationToken token) =>
        Reader(agentId).ScanAsync(sourceRoot, includeArchived, token);

    public Task<RecordPreview> ReadAsync(RecordLocator locator, CancellationToken token) =>
        Reader(locator.AgentId).ReadAsync(locator, token);

    private IAgentRecordReader Reader(string agentId) => _readers.TryGetValue(agentId, out var reader)
        ? reader : throw new NotSupportedException("这个 Agent 尚未接入记录读取。");
}
