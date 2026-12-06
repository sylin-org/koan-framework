using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Observability.Health;
using Koan.Core.Routes;
using Koan.Data.Core;
using Koan.Data.Core.Readiness;
using Koan.Data.Relational;
using Koan.Testing;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Data.Connector.Firebird.Tests.Specs;

/// <summary>
/// Proves Firebird's D9 source node contract and <see cref="FirebirdConnector"/> behavior:
/// server reachability even when database file does not exist yet, gated missing-database Validate/Provision/Verify tiers,
/// <see cref="FirebirdConnector.OnOpen"/> across connection uses, and unreachable probe verdicts.
/// </summary>
public sealed class FirebirdSourceNodeSpec(FirebirdFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<FirebirdFixture>(fixture, output)
{
    public sealed class NodeDoc : Entity
    {
        public string Name { get; set; } = "";
    }

    [Fact]
    public async Task Missing_database_reaches_server_then_provisions_through_lifecycle_and_runs_OnOpen()
    {
        RequireBackingStore();
        var missingDb = $"/var/lib/firebird/data/koan_fb_node_{Guid.CreateVersion7():N}.fdb";
        var builder = FirebirdConnector.Build(Fixture.ConnectionString);
        builder.Database = missingDb;
        var targetCs = builder.ConnectionString;

        // 1. Production without consent: probe reaches server, Validate finds missing DB, ProvisioningGate blocks creation.
        await using (var prodHost = await KoanIntegrationHost.Configure()
                         .WithEnvironment(Environments.Production)
                         .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
                         {
                             ["Koan:Data:Sources:Default:Adapter"] = "firebird",
                             ["Koan:Data:Sources:Default:ConnectionString"] = targetCs,
                             ["Koan:Data:Firebird:ConnectionString"] = targetCs
                         })
                         .ConfigureServices(static s => s.AddKoan())
                         .Start(TestContext.Current.CancellationToken))
        {
            var plan = prodHost.Services.GetRequiredService<DataSourceRegistry>().GetPlan("Default", "firebird");
            var node = prodHost.Services.GetRequiredService<DataSourceNodes>().Source(plan);

            var probe = node.Capabilities.Get<IAdapterProbe>();
            probe.Should().NotBeNull();
            var probed = await probe!.Probe(node.Route!, TestContext.Current.CancellationToken);
            probed.Reachable.Should().BeTrue("Reach probes the server without requiring the target database file to exist");

            var refusal = await FluentActions.Awaiting(() => node.Ready(TestContext.Current.CancellationToken).AsTask())
                .Should().ThrowAsync<NodeNotReadyException>();
            refusal.Which.Reason.Should().Be(AdapterReason.Misconfigured);
            refusal.Which.Correction.Should().Be(ProvisioningGate.Refusal);
            (await FirebirdConnector.DatabaseExists(targetCs, TestContext.Current.CancellationToken)).Should().BeFalse();
        }

        // 2. Test host: missing DB provisions via IRelationalDatabaseCreation, verifies over ReadOnly, serves entities,
        // and fires FirebirdConnector.OnOpen for Shared, Dedicated, and ReadOnly.
        await using var host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:BackgroundServices:Enabled", "false")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "firebird")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", targetCs)
            .WithSetting("Koan:Data:Firebird:ConnectionString", targetCs)
            .ConfigureServices(static s => s.AddKoan())
            .Start(TestContext.Current.CancellationToken);

        var graph = host.Services.GetRequiredService<AdapterGraph>();
        var activePlan = host.Services.GetRequiredService<DataSourceRegistry>().GetPlan("Default", "firebird");
        var activeNode = host.Services.GetRequiredService<DataSourceNodes>().Source(activePlan);
        await activeNode.Ready(TestContext.Current.CancellationToken);

        activeNode.Required.Should().BeTrue();
        activeNode.Status.State.Should().Be(NodeState.Ready);
        (await FirebirdConnector.DatabaseExists(targetCs, TestContext.Current.CancellationToken)).Should().BeTrue();
        graph.Samples().Single(s => s.Component == AdapterGraph.HealthComponentPrefix + activeNode.Id)
            .Status.Should().Be(HealthStatus.Healthy);

        using (host.Enter())
        {
            await new NodeDoc { Name = "provisioned" }.Save(TestContext.Current.CancellationToken);
            (await NodeDoc.All(TestContext.Current.CancellationToken)).Should().ContainSingle(x => x.Name == "provisioned");
        }

        var connector = host.Services.GetRequiredService<FirebirdConnector>();
        var route = new RelationalRoute("Default", targetCs, FirebirdConnector.ResolveUnitKey(targetCs) + "|onopen");

        var onOpenCalls = 0;
        connector.OnOpen(route, (_, _) =>
        {
            onOpenCalls++;
            return ValueTask.CompletedTask;
        });

        await using (await connector.Open(route, ConnectionUse.Shared, TestContext.Current.CancellationToken)) { }
        await using (await connector.Open(route, ConnectionUse.Dedicated, TestContext.Current.CancellationToken)) { }
        await using (await connector.Open(route, ConnectionUse.ReadOnly, TestContext.Current.CancellationToken)) { }
        onOpenCalls.Should().Be(3);
    }

    [Fact]
    public async Task Unreachable_server_probe_answers_unreachable_without_throwing()
    {
        var closedCs = $"DataSource=127.0.0.1;Port={AdapterConformance.ClosedPort()};Database=/var/lib/firebird/data/koan.fdb;User=SYSDBA;Password=probe;Connection timeout=1";
        await using var host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:BackgroundServices:Enabled", "false")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "firebird")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", closedCs)
            .WithSetting("Koan:Data:Firebird:ConnectionString", closedCs)
            .ConfigureServices(static s => s.AddKoan())
            .Start(TestContext.Current.CancellationToken);

        var plan = host.Services.GetRequiredService<DataSourceRegistry>().GetPlan("Default", "firebird");
        var node = host.Services.GetRequiredService<DataSourceNodes>().Source(plan);
        var probe = node.Capabilities.Get<IAdapterProbe>();
        probe.Should().NotBeNull();

        var result = await probe!.Probe(node.Route!, TestContext.Current.CancellationToken);
        result.Reachable.Should().BeFalse();
        result.Reason.Should().Be(AdapterReason.Unreachable);
    }
}
