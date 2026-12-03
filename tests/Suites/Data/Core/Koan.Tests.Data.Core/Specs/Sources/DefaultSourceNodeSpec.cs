using AwesomeAssertions;
using Koan.Core.Nodes;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Readiness;
using Koan.Data.Core.Routing;
using Koan.Tests.Data.Core.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Sources;

/// <summary>
/// The node of the source a host elects as its default is in the graph from boot and carries
/// <see cref="IDataDefaultSource"/>, so a node elsewhere can depend on it by capability; the node a route binds on first
/// use is that same node. Another source's node does not carry the capability.
/// </summary>
public sealed class DefaultSourceNodeSpec
{
    public sealed class DefaultNodeDoc : Entity { public string Title { get; set; } = ""; }

    [Fact]
    public void The_default_node_carries_the_capability_and_is_the_node_its_route_answers()
    {
        var graph = new AdapterGraph(TimeProvider.System);
        var nodes = new DataSourceNodes(graph);
        var elected = new DataSourcePlan("Default", "spy", StorageLifecycle.Managed, DataSourceAccess.ReadWrite, "route-a", "a");
        var other = new DataSourcePlan("Reports", "spy", StorageLifecycle.Managed, DataSourceAccess.ReadWrite, "route-b", "b");

        var declared = nodes.DeclareDefault(elected);

        declared.Capabilities.Has(typeof(IDataDefaultSource)).Should().BeTrue();
        nodes.Source(elected).Should().BeSameAs(declared, "first use answers the node declared at boot");
        nodes.Source(other).Capabilities.Has(typeof(IDataDefaultSource)).Should().BeFalse();
        graph.Nodes.Where(static node => node.Capabilities.Has(typeof(IDataDefaultSource))).Should().ContainSingle();
    }

    [Fact]
    public async Task A_host_declares_its_elected_default_at_boot_and_an_Entity_binds_that_node()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create();
        var graph = runtime.Services.GetRequiredService<AdapterGraph>();

        var declared = graph.Nodes.Where(static node => node.Capabilities.Has(typeof(IDataDefaultSource))).Should().ContainSingle().Subject;

        await new DefaultNodeDoc { Title = "binds" }.Save();
        var elected = runtime.Services.GetRequiredService<DefaultDataRouteAuthority>().Current.Plan;
        runtime.Services.GetRequiredService<DataSourceNodes>().Source(elected).Should().BeSameAs(declared);
    }
}
