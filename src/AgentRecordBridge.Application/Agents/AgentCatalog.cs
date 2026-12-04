using AgentRecordBridge.Abstractions.Agents;
using AgentRecordBridge.Domain.Agents;

namespace AgentRecordBridge.Application.Agents;

/// <summary>A UI-independent, validated snapshot of registered adapters.</summary>
public sealed class AgentCatalog
{
    public IReadOnlyList<AgentDescriptor> Agents { get; }

    public AgentCatalog(IEnumerable<IAgentAdapter> adapters)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        var descriptors = new List<AgentDescriptor>();
        var identifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var adapter in adapters)
        {
            ArgumentNullException.ThrowIfNull(adapter);
            var descriptor = adapter.Descriptor;
            ArgumentNullException.ThrowIfNull(descriptor);
            if (string.IsNullOrWhiteSpace(descriptor.Id) || descriptor.Id != descriptor.Id.Trim())
            {
                throw new ArgumentException("Adapter IDs must be nonempty and have no surrounding whitespace.", nameof(adapters));
            }

            if (!identifiers.Add(descriptor.Id))
            {
                throw new ArgumentException($"Duplicate adapter ID: {descriptor.Id}", nameof(adapters));
            }

            descriptors.Add(descriptor);
        }

        Agents = descriptors.AsReadOnly();
    }
}
