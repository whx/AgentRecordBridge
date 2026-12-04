using AgentRecordBridge.Domain.Agents;

namespace AgentRecordBridge.Abstractions.Agents;

/// <summary>
/// Registration contract. Readers opt into IAgentRecordReader separately;
/// descriptor registration alone grants no I/O capability.
/// </summary>
public interface IAgentAdapter
{
    AgentDescriptor Descriptor { get; }
}
