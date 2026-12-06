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

namespace Koan.Data.Connector.Postgres.Tests.Specs;

/// <summary>
/// Proves PostgreSQL's D9 source node contract and <see cref="NpgsqlConnector"/> behavior:
/// maintenance-database server reachability, gated missing-database Validate/Provision/Verify tiers,
/// unelected silence, and <see cref="NpgsqlConnector.OnOpen"/> across connection uses.
/// </summary>
public sealed class PostgresSourceNodeSpec(PostgresFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<PostgresFixture>(fixture, output)
{
    public sealed class NodeDoc : Entity
    {
        public string Name { get; set; } = "";
    }

    [Fact]
    public async Task Missing_database_reaches_via_maintenance_then_provisions_through_lifecycle_and_runs_OnOpen()
    {
        RequireBackingStore();
        var missingDb = "koan_pg_node_" + Guid.CreateVersion7().ToString("n")[..12];
        var targetCs = new NpgsqlConnectionStringBuilder(Fixture.ConnectionString) { Database = missingDb }.ConnectionString;

        try
        {
            // 1. Production without consent: server probe reaches maintenance DB, Validate finds missing DB,
            // ProvisioningGate blocks CreateDatabase before Provision runs, and target DB is NOT created.
            await using (var prodHost = await KoanIntegrationHost.Configure()
                             .WithEnvironment(Environments.Production)
                             .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
                             {
                                 ["Koan:Data:Sources:Default:Adapter"] = "postgres",
                                 ["Koan:Data:Sources:Default:ConnectionString"] = targetCs,
                                 ["Koan:Data:Postgres:ConnectionString"] = targetCs
                             })
                             .ConfigureServices(static s => s.AddKoan())
                             .Start(TestContext.Current.CancellationToken))
            {
                var plan = prodHost.Services.GetRequiredService<DataSourceRegistry>().GetPlan("Default", "postgres");
                var node = prodHost.Services.GetRequiredService<DataSourceNodes>().Source(plan);

                var probe = node.Capabilities.Get<IAdapterProbe>();
                probe.Should().NotBeNull();
                var probed = await probe!.Probe(node.Route!, TestContext.Current.CancellationToken);
                probed.Reachable.Should().BeTrue("Reach probes the maintenance database without requiring the target DB to exist");

                var refusal = await FluentActions.Awaiting(() => node.Ready(TestContext.Current.CancellationToken).AsTask())
                    .Should().ThrowAsync<NodeNotReadyException>();
                refusal.Which.Reason.Should().Be(AdapterReason.Misconfigured);
                refusal.Which.Correction.Should().Be(ProvisioningGate.Refusal);
                (await DatabaseExists(missingDb)).Should().BeFalse();
            }

            // 2. Test host: missing DB is provisioned via IRelationalDatabaseCreation, verified over ReadOnly,
            // serves entities, and fires NpgsqlConnector.OnOpen for Shared, Dedicated, and ReadOnly.
            await using var host = await KoanIntegrationHost.Configure()
                .WithSetting("Koan:Environment", "Test")
                .WithSetting("Koan:BackgroundServices:Enabled", "false")
                .WithSetting("Koan:Data:Sources:Default:Adapter", "postgres")
                .WithSetting("Koan:Data:Sources:Default:ConnectionString", targetCs)
                .WithSetting("Koan:Data:Postgres:ConnectionString", targetCs)
                .ConfigureServices(static s => s.AddKoan())
                .Start(TestContext.Current.CancellationToken);

            var graph = host.Services.GetRequiredService<AdapterGraph>();
            var activePlan = host.Services.GetRequiredService<DataSourceRegistry>().GetPlan("Default", "postgres");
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
        var maint = NpgsqlConnector.MaintenanceConnectionString(Fixture.ConnectionString);
        await using var conn = new NpgsqlConnection(maint);
        await conn.OpenAsync(CancellationToken.None);
        await using var cmd = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = $1", conn)
        { Parameters = { new NpgsqlParameter { Value = database } } };
        return await cmd.ExecuteScalarAsync(CancellationToken.None) is not null;
    }

    private async Task DropDatabase(string database)
    {
        var maint = NpgsqlConnector.MaintenanceConnectionString(Fixture.ConnectionString);
        await using var conn = new NpgsqlConnection(maint);
        await conn.OpenAsync(CancellationToken.None);
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)", conn);
        await cmd.ExecuteNonQueryAsync(CancellationToken.None);
    }
}
