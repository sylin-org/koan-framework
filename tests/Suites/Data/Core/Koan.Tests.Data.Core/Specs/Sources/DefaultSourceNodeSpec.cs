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
/// The stable default node carries <see cref="IDataDefaultSource"/> and depends on the elected physical route.
/// </summary>
public sealed class DefaultSourceNodeSpec
{
    public sealed class DefaultNodeDoc : Entity { public string Title { get; set; } = ""; }

    [Fact]
    public void The_default_node_carries_the_capability_even_when_the_physical_node_was_declared_first()
    {
        using var graph = new AdapterGraph(TimeProvider.System);
        var nodes = new DataSourceNodes(graph);
        var elected = new DataSourcePlan("Default", "spy", StorageLifecycle.Managed, DataSourceAccess.ReadWrite, "route-a", "a");
        var other = new DataSourcePlan("Reports", "spy", StorageLifecycle.Managed, DataSourceAccess.ReadWrite, "route-b", "b");

        var physical = nodes.Source(elected);
        var declared = nodes.DeclareDefault(elected);

        declared.Capabilities.Has(typeof(IDataDefaultSource)).Should().BeTrue();
        declared.Id.Should().Be("data:default");
        declared.Declaration.Dependencies.Should().Equal(NodeDependency.On(physical.Id));
        physical.Capabilities.Has(typeof(IDataDefaultSource)).Should().BeFalse();
        nodes.Source(other).Capabilities.Has(typeof(IDataDefaultSource)).Should().BeFalse();
        graph.Nodes.Where(static node => node.Capabilities.Has(typeof(IDataDefaultSource))).Should().ContainSingle();
    }

    [Fact]
    public async Task A_host_declares_the_default_dependency_at_boot_and_an_Entity_binds_the_physical_node()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create();
        var graph = runtime.Services.GetRequiredService<AdapterGraph>();

        var declared = graph.Nodes.Where(static node => node.Capabilities.Has(typeof(IDataDefaultSource))).Should().ContainSingle().Subject;

        await new DefaultNodeDoc { Title = "binds" }.Save();
        var elected = runtime.Services.GetRequiredService<DefaultDataRouteAuthority>().Current.Plan;
        var physical = runtime.Services.GetRequiredService<DataSourceNodes>().Source(elected);
        declared.Declaration.Dependencies.Should().Equal(NodeDependency.On(physical.Id));
        physical.Capabilities.Has(typeof(IDataDefaultSource)).Should().BeFalse();
    }
}
