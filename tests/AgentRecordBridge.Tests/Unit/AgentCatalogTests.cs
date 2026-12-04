using AgentRecordBridge.Abstractions.Agents;
using AgentRecordBridge.Application.Agents;
using AgentRecordBridge.Domain.Agents;

namespace AgentRecordBridge.Tests.Unit;

public sealed class AgentCatalogTests
{
    [Fact]
    public void New_adapter_can_join_without_changing_catalog()
    {
        var adapters = new List<IAgentAdapter>
        {
            new SampleAdapter("codex"),
            new SampleAdapter("workbuddy"),
            new SampleAdapter("dsh"),
            new SampleAdapter("fourth-agent"),
        };

        var catalog = new AgentCatalog(adapters);
        adapters.Clear();

        Assert.Equal(4, catalog.Agents.Count);
        Assert.Contains(catalog.Agents, agent => agent.Id == "fourth-agent");
    }

    [Fact]
    public void Duplicate_ids_are_rejected_case_insensitively()
    {
        Assert.Throws<ArgumentException>(() => new AgentCatalog(
            [new SampleAdapter("codex"), new SampleAdapter("CODEX")]));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(" codex")]
    [InlineData("codex ")]
    public void Invalid_ids_cannot_enter_registry(string id)
    {
        Assert.Throws<ArgumentException>(() => new AgentCatalog([new SampleAdapter(id)]));
    }

    [Fact]
    public void An_empty_catalog_is_valid()
    {
        Assert.Empty(new AgentCatalog([]).Agents);
    }

    private sealed class SampleAdapter(string id) : IAgentAdapter
    {
        public AgentDescriptor Descriptor { get; } = new(
            id, id, "Synthetic adapter", AgentCapabilities.None, AdapterMaturity.Planned);
    }
}
