using AgentRecordBridge.Abstractions.Agents;
using AgentRecordBridge.Domain.Agents;

namespace AgentRecordBridge.Adapters.Dsh;

public sealed class DshAdapter : IAgentAdapter
{
    public AgentDescriptor Descriptor { get; } = new(
        "dsh", "DeepSeek dsh", "默认 JSONL 后端、Zstandard 日志和文件引用的适配。",
        AgentCapabilities.None, AdapterMaturity.Planned);
}
