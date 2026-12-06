using Koan.Core;
using Koan.Core.Nodes;
using Koan.Core.Observability.Health;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Core.Readiness;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.SqlServer.Tests.Specs.Health;

public sealed class SqlServerCapabilitiesAndHealthTests(SqlServerFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<SqlServerFixture>(fixture, output)
{
    [Fact]
    public async Task Capabilities_and_health_are_reported()
    {
        RequireBackingStore();
        await using var host = await Boot();

        var plan = host.Services.GetRequiredService<DataSourceRegistry>().GetPlan("Default", "sqlserver");
        var node = host.Services.GetRequiredService<DataSourceNodes>().Source(plan);
        await node.Ready(TestContext.Current.CancellationToken);

        node.Status.State.Should().Be(NodeState.Ready);
        var graph = host.Services.GetRequiredService<AdapterGraph>();
        graph.Samples().Single(s => s.Component == AdapterGraph.HealthComponentPrefix + node.Id)
            .Status.Should().Be(HealthStatus.Healthy);

        var data = host.Services.GetRequiredService<IDataService>();
        var repo = data.GetRepository<TestEntity, string>();

        // D6: negotiate via DataCapabilities.For(...).
        var caps = DataCapabilities.For(repo, repo.GetType().Name);
        caps.RawQuery.Should().BeTrue();
        caps.Linq.Should().BeTrue();
        caps.AtomicBatch.Should().BeTrue();
        caps.BulkRemove.Should().BeTrue();
        caps.BulkWrite.Should().BeTrue();
    }

    public sealed record TestEntity(string Id) : IEntity<string>
    {
        public string? Name { get; init; }
        public int Age { get; init; }
    }
}
