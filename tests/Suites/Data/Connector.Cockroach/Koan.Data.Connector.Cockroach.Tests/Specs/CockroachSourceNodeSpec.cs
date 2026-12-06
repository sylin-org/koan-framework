using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Observability.Health;
using Koan.Core.Routes;
using Koan.Data.Core;
using Koan.Data.Core.Readiness;
using Koan.Data.Relational;
using Koan.Data.Relational.Npgsql;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Koan.Data.Connector.Cockroach.Tests.Specs;

/// <summary>
/// Proves CockroachDB's D9 source node contract and shared <see cref="NpgsqlConnector"/> integration:
/// maintenance-database (<c>defaultdb</c>) server reachability, gated missing-database Validate/Provision/Verify tiers,
/// and <see cref="NpgsqlConnector.OnOpen"/> across connection uses.
/// </summary>
public sealed class CockroachSourceNodeSpec(CockroachFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<CockroachFixture>(fixture, output)
{
    public sealed class NodeDoc : Entity
    {
        public string Name { get; set; } = "";
    }

    [Fact]
    public async Task Missing_database_reaches_via_defaultdb_then_provisions_through_lifecycle()
    {
        RequireBackingStore();
        var missingDb = "koan_crdb_node_" + Guid.CreateVersion7().ToString("n")[..12];
        var targetCs = new NpgsqlConnectionStringBuilder(Fixture.ConnectionString) { Database = missingDb }.ConnectionString;

        try
        {
            // 1. Production without consent: server probe reaches defaultdb, Validate finds missing DB,
            // ProvisioningGate blocks CreateDatabase before Provision runs, and target DB is NOT created.
            await using (var prodHost = await KoanIntegrationHost.Configure()
                             .WithEnvironment(Environments.Production)
                             .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
                             {
                                 ["Koan:Data:Sources:Default:Adapter"] = "cockroach",
                                 ["Koan:Data:Sources:Default:ConnectionString"] = targetCs,
                                 ["Koan:Data:Cockroach:ConnectionString"] = targetCs
                             })
                             .ConfigureServices(static s => s.AddKoan())
                             .Start(TestContext.Current.CancellationToken))
            {
                var plan = prodHost.Services.GetRequiredService<DataSourceRegistry>().GetPlan("Default", "cockroach");
                var node = prodHost.Services.GetRequiredService<DataSourceNodes>().Source(plan);

                var probe = node.Capabilities.Get<IAdapterProbe>();
                probe.Should().NotBeNull();
                var probed = await probe!.Probe(node.Route!, TestContext.Current.CancellationToken);
                probed.Reachable.Should().BeTrue("Reach probes defaultdb without requiring the target DB to exist");

                var refusal = await FluentActions.Awaiting(() => node.Ready(TestContext.Current.CancellationToken).AsTask())
                    .Should().ThrowAsync<NodeNotReadyException>();
                refusal.Which.Reason.Should().Be(AdapterReason.Misconfigured);
                refusal.Which.Correction.Should().Be(ProvisioningGate.Refusal);
                (await DatabaseExists(missingDb)).Should().BeFalse();
            }

            // 2. Test host: missing DB is provisioned via IRelationalDatabaseCreation, verified over ReadOnly,
            // serves entities, and fires NpgsqlConnector.OnOpen cleanly.
            await using var host = await KoanIntegrationHost.Configure()
                .WithSetting("Koan:Environment", "Test")
                .WithSetting("Koan:BackgroundServices:Enabled", "false")
                .WithSetting("Koan:Data:Sources:Default:Adapter", "cockroach")
                .WithSetting("Koan:Data:Sources:Default:ConnectionString", targetCs)
                .WithSetting("Koan:Data:Cockroach:ConnectionString", targetCs)
                .ConfigureServices(static s => s.AddKoan())
                .Start(TestContext.Current.CancellationToken);

            var graph = host.Services.GetRequiredService<AdapterGraph>();
            var activePlan = host.Services.GetRequiredService<DataSourceRegistry>().GetPlan("Default", "cockroach");
            var activeNode = host.Services.GetRequiredService<DataSourceNodes>().Source(activePlan);
            await activeNode.Ready(TestContext.Current.CancellationToken);

            activeNode.Required.Should().BeTrue();
            activeNode.Status.State.Should().Be(NodeState.Ready);
            (await DatabaseExists(missingDb)).Should().BeTrue();
            graph.Samples().Single(s => s.Component == AdapterGraph.HealthComponentPrefix + activeNode.Id)
                .Status.Should().Be(HealthStatus.Healthy);

            using (host.Enter())
            {
                await new NodeDoc { Name = "provisioned" }.Save(TestContext.Current.CancellationToken);
                (await NodeDoc.All(TestContext.Current.CancellationToken)).Should().ContainSingle(x => x.Name == "provisioned");
            }

            var connector = host.Services.GetRequiredService<NpgsqlConnector>();
            var route = new RelationalRoute("Default", targetCs, NpgsqlConnector.ResolveUnitKey(targetCs, "onopen_spec"));
            connector.DataSource(route).Should().NotBeNull();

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
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await DropDatabase(missingDb);
        }
    }

    private async Task<bool> DatabaseExists(string database)
    {
        var maint = NpgsqlConnector.MaintenanceConnectionString(Fixture.ConnectionString, "defaultdb");
        await using var conn = new NpgsqlConnection(maint);
        await conn.OpenAsync(CancellationToken.None);
        await using var cmd = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = $1", conn)
        { Parameters = { new NpgsqlParameter { Value = database } } };
        return await cmd.ExecuteScalarAsync(CancellationToken.None) is not null;
    }

    private async Task DropDatabase(string database)
    {
        var maint = NpgsqlConnector.MaintenanceConnectionString(Fixture.ConnectionString, "defaultdb");
        await using var conn = new NpgsqlConnection(maint);
        await conn.OpenAsync(CancellationToken.None);
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{database}\" CASCADE", conn);
        await cmd.ExecuteNonQueryAsync(CancellationToken.None);
    }
}
