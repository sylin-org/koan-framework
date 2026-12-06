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
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Data.Connector.SqlServer.Tests.Specs;

/// <summary>
/// Proves SQL Server's D9 source node contract and <see cref="SqlServerConnector"/> behavior:
/// <c>master</c> server reachability, gated missing-database Validate/Provision/Verify tiers,
/// <see cref="SqlServerConnector.OnOpen"/> across connection uses, and unreachable probe verdicts.
/// </summary>
public sealed class SqlServerSourceNodeSpec(SqlServerFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<SqlServerFixture>(fixture, output)
{
    public sealed class NodeDoc : Entity
    {
        public string Name { get; set; } = "";
    }

    [Fact]
    public async Task Missing_database_reaches_via_master_then_provisions_through_lifecycle_and_runs_OnOpen()
    {
        RequireBackingStore();
        var missingDb = "koan_mssql_node_" + Guid.CreateVersion7().ToString("n")[..12];
        var targetCs = new SqlConnectionStringBuilder(Fixture.ConnectionString) { InitialCatalog = missingDb }.ConnectionString;

        try
        {
            // 1. Production without consent: probe reaches master, Validate finds missing DB, ProvisioningGate blocks creation.
            await using (var prodHost = await KoanIntegrationHost.Configure()
                             .WithEnvironment(Environments.Production)
                             .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
                             {
                                 ["Koan:Data:Sources:Default:Adapter"] = "sqlserver",
                                 ["Koan:Data:Sources:Default:ConnectionString"] = targetCs,
                                 ["Koan:Data:SqlServer:ConnectionString"] = targetCs
                             })
                             .ConfigureServices(static s => s.AddKoan())
                             .Start(TestContext.Current.CancellationToken))
            {
                var plan = prodHost.Services.GetRequiredService<DataSourceRegistry>().GetPlan("Default", "sqlserver");
                var node = prodHost.Services.GetRequiredService<DataSourceNodes>().Source(plan);

                var probe = node.Capabilities.Get<IAdapterProbe>();
                probe.Should().NotBeNull();
                var probed = await probe!.Probe(node.Route!, TestContext.Current.CancellationToken);
                probed.Reachable.Should().BeTrue("Reach probes master without requiring the target DB to exist");

                var refusal = await FluentActions.Awaiting(() => node.Ready(TestContext.Current.CancellationToken).AsTask())
                    .Should().ThrowAsync<NodeNotReadyException>();
                refusal.Which.Reason.Should().Be(AdapterReason.Misconfigured);
                refusal.Which.Correction.Should().Be(ProvisioningGate.Refusal);
                (await SqlServerConnector.DatabaseExists(targetCs, TestContext.Current.CancellationToken)).Should().BeFalse();
            }

            // 2. Test host: missing DB provisions via IRelationalDatabaseCreation, verifies over ReadOnly, serves entities,
            // and fires SqlServerConnector.OnOpen for Shared, Dedicated, and ReadOnly.
            await using var host = await KoanIntegrationHost.Configure()
                .WithSetting("Koan:Environment", "Test")
                .WithSetting("Koan:BackgroundServices:Enabled", "false")
                .WithSetting("Koan:Data:Sources:Default:Adapter", "sqlserver")
                .WithSetting("Koan:Data:Sources:Default:ConnectionString", targetCs)
                .WithSetting("Koan:Data:SqlServer:ConnectionString", targetCs)
                .ConfigureServices(static s => s.AddKoan())
                .Start(TestContext.Current.CancellationToken);

            var graph = host.Services.GetRequiredService<AdapterGraph>();
            var activePlan = host.Services.GetRequiredService<DataSourceRegistry>().GetPlan("Default", "sqlserver");
            var activeNode = host.Services.GetRequiredService<DataSourceNodes>().Source(activePlan);
            await activeNode.Ready(TestContext.Current.CancellationToken);

            activeNode.Required.Should().BeTrue();
            activeNode.Status.State.Should().Be(NodeState.Ready);
            (await SqlServerConnector.DatabaseExists(targetCs, TestContext.Current.CancellationToken)).Should().BeTrue();
            graph.Samples().Single(s => s.Component == AdapterGraph.HealthComponentPrefix + activeNode.Id)
                .Status.Should().Be(HealthStatus.Healthy);

            using (host.Enter())
            {
                await new NodeDoc { Name = "provisioned" }.Save(TestContext.Current.CancellationToken);
                (await NodeDoc.All(TestContext.Current.CancellationToken)).Should().ContainSingle(x => x.Name == "provisioned");
            }

            var connector = host.Services.GetRequiredService<SqlServerConnector>();
            var route = new RelationalRoute("Default", targetCs, SqlServerConnector.ResolveUnitKey(targetCs) + "|onopen");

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
            SqlConnection.ClearAllPools();
            await DropDatabase(missingDb);
        }
    }

    [Fact]
    public async Task Unreachable_server_probe_answers_unreachable_without_throwing()
    {
        var closedCs = $"Server=127.0.0.1,{AdapterConformance.ClosedPort()};Database=koan;User Id=probe;Password=probe;TrustServerCertificate=True;Connect Timeout=1";
        await using var host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:BackgroundServices:Enabled", "false")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "sqlserver")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", closedCs)
            .WithSetting("Koan:Data:SqlServer:ConnectionString", closedCs)
            .ConfigureServices(static s => s.AddKoan())
            .Start(TestContext.Current.CancellationToken);

        var plan = host.Services.GetRequiredService<DataSourceRegistry>().GetPlan("Default", "sqlserver");
        var node = host.Services.GetRequiredService<DataSourceNodes>().Source(plan);
        var probe = node.Capabilities.Get<IAdapterProbe>();
        probe.Should().NotBeNull();

        var result = await probe!.Probe(node.Route!, TestContext.Current.CancellationToken);
        result.Reachable.Should().BeFalse();
        result.Reason.Should().Be(AdapterReason.Unreachable);
    }

    private async Task DropDatabase(string database)
    {
        var maint = SqlServerConnector.MaintenanceConnectionString(Fixture.ConnectionString);
        await using var conn = new SqlConnection(maint);
        await conn.OpenAsync(CancellationToken.None);
        await using var cmd = new SqlCommand(
            $"IF DB_ID(N'{database}') IS NOT NULL BEGIN ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]; END",
            conn);
        await cmd.ExecuteNonQueryAsync(CancellationToken.None);
    }
}
