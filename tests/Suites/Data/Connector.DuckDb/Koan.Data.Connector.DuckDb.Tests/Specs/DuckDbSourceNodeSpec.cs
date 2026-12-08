using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Hosting.App;
using Koan.Core.Nodes;
using Koan.Core.Observability.Health;
using Koan.Core.Routes;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Core.Readiness;
using Koan.Data.Relational;
using Koan.Data.Relational.Execution;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.DuckDb.Tests.Specs;

/// <summary>
/// Proves DuckDB's D9 source node contract (<c>RelationalProbe</c>, Validate/Provision/Verify lifecycle,
/// unelected silence on disk, per-source attribution, and <see cref="DuckDbConnector.OnOpen"/> hooks).
/// </summary>
public sealed class DuckDbSourceNodeSpec
{
    public sealed class NodeRecord : Entity
    {
        public string Value { get; set; } = "";
    }

    [DataAdapter("duckdb")]
    public sealed class ExplicitDuckDbRecord : Entity
    {
        public string Value { get; set; } = "";
    }

    [Fact]
    public async Task Available_but_unelected_duckdb_creates_no_node_and_does_not_touch_disk()
    {
        var databasePath = TempDatabase("inactive");
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSetting("Koan:Environment", "Test")
                .WithSetting("Koan:Data:DuckDb:ConnectionString", Connection(databasePath))
                .ConfigureServices(services =>
                {
                    services.AddKoan();
                    services.AddSingleton<Koan.Data.Abstractions.Stores.IDataStoreFactory, HigherPriorityAdapter>();
                })
                .Start(TestContext.Current.CancellationToken);

            var graph = host.Services.GetRequiredService<AdapterGraph>();
            graph.Nodes.Should().NotContain(n => n.Declaration.Provider == "duckdb" && n.Declaration.ElectionKey == "Default");
            File.Exists(databasePath).Should().BeFalse();
        }
        finally
        {
            DeleteDb(databasePath);
        }
    }

    [Fact]
    public async Task Runtime_repository_use_activates_duckdb_node_but_entity_description_does_not()
    {
        var databasePath = TempDatabase("runtime-participation");
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSetting("Koan:Environment", "Test")
                .WithSetting("Koan:Data:DuckDb:ConnectionString", Connection(databasePath))
                .ConfigureServices(services =>
                {
                    services.AddKoan();
                    services.AddSingleton<Koan.Data.Abstractions.Stores.IDataStoreFactory, HigherPriorityAdapter>();
                })
                .Start(TestContext.Current.CancellationToken);

            var graph = host.Services.GetRequiredService<AdapterGraph>();
            var registry = host.Services.GetRequiredService<DataSourceRegistry>();

            _ = AggregateConfigs.Get<ExplicitDuckDbRecord, string>(host.Services);
            graph.Nodes.Should().NotContain(n => n.Declaration.Provider == "duckdb");
            File.Exists(databasePath).Should().BeFalse();

            using var hostScope = AppHost.PushScope(host.Services);
            var saved = await new ExplicitDuckDbRecord { Value = "selected-at-runtime" }.Save();
            (await ExplicitDuckDbRecord.Get(saved.Id))!.Value.Should().Be("selected-at-runtime");

            var plan = registry.GetPlan("Default", "duckdb");
            var node = host.Services.GetRequiredService<DataSourceNodes>().Source(plan);
            node.Status.State.Should().Be(NodeState.Ready);
            graph.Samples().Single(s => s.Component == AdapterGraph.HealthComponentPrefix + node.Id)
                .Status.Should().Be(HealthStatus.Healthy);
            File.Exists(databasePath).Should().BeTrue();
        }
        finally
        {
            DeleteDb(databasePath);
        }
    }

    [Fact]
    public async Task Direct_execution_writes_to_the_configured_duckdb_file_only_when_executed()
    {
        var databasePath = TempDatabase("direct-participation");
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSetting("Koan:Environment", "Test")
                .WithSetting("Koan:Data:DuckDb:ConnectionString", Connection(databasePath))
                .ConfigureServices(services =>
                {
                    services.AddKoan();
                    services.AddSingleton<Koan.Data.Abstractions.Stores.IDataStoreFactory, HigherPriorityAdapter>();
                })
                .Start(TestContext.Current.CancellationToken);

            var direct = host.Services.GetRequiredService<IDataService>().Direct(adapter: "duckdb");
            File.Exists(databasePath).Should().BeFalse();

            await direct.Execute("CREATE TABLE direct_participation_probe (value TEXT NOT NULL)");
            File.Exists(databasePath).Should().BeTrue();
        }
        finally
        {
            DeleteDb(databasePath);
        }
    }

    [Fact]
    public async Task Elected_default_duckdb_source_provisions_and_reports_ready_without_touching_fallback()
    {
        var databasePath = TempDatabase("active");
        var fallbackPath = TempDatabase("unused-fallback");
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSetting("Koan:Environment", "Test")
                .WithSetting("Koan:Data:Sources:Default:Adapter", "duckdb")
                .WithSetting("Koan:Data:Sources:Default:ConnectionString", Connection(databasePath))
                .WithSetting("Koan:Data:DuckDb:ConnectionString", Connection(fallbackPath))
                .ConfigureServices(services => services.AddKoan())
                .Start(TestContext.Current.CancellationToken);

            var registry = host.Services.GetRequiredService<DataSourceRegistry>();
            var plan = registry.GetPlan("Default", "duckdb");
            var node = host.Services.GetRequiredService<DataSourceNodes>().Source(plan);
            await node.Ready(TestContext.Current.CancellationToken);

            node.Required.Should().BeTrue();
            node.Status.State.Should().Be(NodeState.Ready);
            File.Exists(databasePath).Should().BeTrue();
            File.Exists(fallbackPath).Should().BeFalse();

            using var hostScope = AppHost.PushScope(host.Services);
            var saved = await new NodeRecord { Value = "same-target" }.Save();
            (await NodeRecord.Get(saved.Id))!.Value.Should().Be("same-target");
            File.Exists(fallbackPath).Should().BeFalse();
        }
        finally
        {
            DeleteDb(databasePath);
            DeleteDb(fallbackPath);
        }
    }

    [Fact]
    public async Task Configured_named_duckdb_source_stays_inactive_until_selected_then_activates_its_own_node()
    {
        var databasePath = TempDatabase("archive");
        var fallbackPath = TempDatabase("named-unused-fallback");
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSetting("Koan:Environment", "Test")
                .WithSetting("Koan:Data:Sources:Archive:Adapter", "duckdb")
                .WithSetting("Koan:Data:Sources:Archive:ConnectionString", Connection(databasePath))
                .WithSetting("Koan:Data:DuckDb:ConnectionString", Connection(fallbackPath))
                .ConfigureServices(services =>
                {
                    services.AddKoan();
                    services.AddSingleton<Koan.Data.Abstractions.Stores.IDataStoreFactory, HigherPriorityAdapter>();
                })
                .Start(TestContext.Current.CancellationToken);

            var graph = host.Services.GetRequiredService<AdapterGraph>();
            var registry = host.Services.GetRequiredService<DataSourceRegistry>();
            graph.Nodes.Should().NotContain(n => n.Declaration.ElectionKey == "Archive");
            File.Exists(databasePath).Should().BeFalse();

            using var hostScope = AppHost.PushScope(host.Services);
            using (EntityContext.Source("Archive"))
            {
                await new NodeRecord { Value = "selected" }.Save();
            }

            var plan = registry.GetPlan("Archive", "duckdb");
            var node = host.Services.GetRequiredService<DataSourceNodes>().Source(plan);
            node.Status.State.Should().Be(NodeState.Ready);
            File.Exists(databasePath).Should().BeTrue();
            File.Exists(fallbackPath).Should().BeFalse();
        }
        finally
        {
            DeleteDb(databasePath);
            DeleteDb(fallbackPath);
        }
    }

    [Fact]
    public async Task Fresh_host_with_missing_directory_and_NoDdl_probes_healthy_without_creating_directories()
    {
        var root = Path.Combine(Path.GetTempPath(), $"koan-duckdb-fresh-{Guid.CreateVersion7():n}");
        Directory.CreateDirectory(root);
        var databasePath = Path.Combine(root, ".koan", "data", "Koan.duckdb");
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSetting("Koan:Environment", "Test")
                .WithSetting("Koan:Data:Sources:Default:Adapter", "duckdb")
                .WithSetting("Koan:Data:Sources:Default:ConnectionString", Connection(databasePath))
                .WithSetting("Koan:Data:DuckDb:DdlPolicy", "NoDdl")
                .ConfigureServices(services => services.AddKoan())
                .Start(TestContext.Current.CancellationToken);

            var registry = host.Services.GetRequiredService<DataSourceRegistry>();
            var plan = registry.GetPlan("Default", "duckdb");
            var node = host.Services.GetRequiredService<DataSourceNodes>().Source(plan);
            await node.Ready(TestContext.Current.CancellationToken);

            node.Status.State.Should().Be(NodeState.Ready);
            var probe = node.Capabilities.Get<IAdapterProbe>().Should().BeOfType<RelationalProbe>().Subject;
            var probed = await probe.Probe(node.Route!, TestContext.Current.CancellationToken);
            probed.Reachable.Should().BeTrue();
            Directory.Exists(Path.Combine(root, ".koan")).Should().BeFalse("probe/NoDdl readiness must not create .koan");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Selected_duckdb_reports_unavailable_when_its_database_path_is_a_directory_or_under_a_file()
    {
        var existingDir = Path.Combine(Path.GetTempPath(), $"koan-duckdb-dir-{Guid.CreateVersion7():n}");
        Directory.CreateDirectory(existingDir);
        var occupiedFile = TempDatabase("occupied-parent");
        await File.WriteAllTextAsync(occupiedFile, "not-a-directory", TestContext.Current.CancellationToken);
        try
        {
            // Case 1: path points to an existing directory -> Unavailable + Misconfigured.
            await using (var dirHost = await KoanIntegrationHost.Configure()
                             .WithSetting("Koan:Environment", "Test")
                             .WithSetting("Koan:Data:Sources:Default:Adapter", "duckdb")
                             .WithSetting("Koan:Data:Sources:Default:ConnectionString", Connection(existingDir))
                             .ConfigureServices(services => services.AddKoan())
                             .Start(TestContext.Current.CancellationToken))
            {
                var plan = dirHost.Services.GetRequiredService<DataSourceRegistry>().GetPlan("Default", "duckdb");
                var node = dirHost.Services.GetRequiredService<DataSourceNodes>().Source(plan);

                await FluentActions.Awaiting(() => node.Ready(TestContext.Current.CancellationToken).AsTask())
                    .Should().ThrowAsync<NodeNotReadyException>();
                node.Status.State.Should().Be(NodeState.Unavailable);
                node.Status.Reason.Should().Be(AdapterReason.Misconfigured);
            }

            // Case 2: ancestor path is a regular file -> probe reports Unreachable.
            var underFile = Path.Combine(occupiedFile, "health.duckdb");
            await using var fileHost = await KoanIntegrationHost.Configure()
                .WithSetting("Koan:Environment", "Test")
                .WithSetting("Koan:Data:Sources:Default:Adapter", "duckdb")
                .WithSetting("Koan:Data:Sources:Default:ConnectionString", Connection(underFile))
                .ConfigureServices(services => services.AddKoan())
                .Start(TestContext.Current.CancellationToken);

            var blockedPlan = fileHost.Services.GetRequiredService<DataSourceRegistry>().GetPlan("Default", "duckdb");
            var blockedNode = fileHost.Services.GetRequiredService<DataSourceNodes>().Source(blockedPlan);
            var probe = blockedNode.Capabilities.Get<IAdapterProbe>().Should().BeOfType<RelationalProbe>().Subject;
            var result = await probe.Probe(blockedNode.Route!, TestContext.Current.CancellationToken);
            result.Reachable.Should().BeFalse();
            result.Reason.Should().Be(AdapterReason.Unreachable);
        }
        finally
        {
            DeleteDb(occupiedFile);
            if (Directory.Exists(existingDir)) Directory.Delete(existingDir, recursive: true);
        }
    }

    [Fact]
    public async Task DuckDbConnector_OnOpen_hooks_run_for_every_connection_use()
    {
        var databasePath = TempDatabase("on-open");
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSetting("Koan:Environment", "Test")
                .WithSetting("Koan:Data:Sources:Default:Adapter", "duckdb")
                .WithSetting("Koan:Data:Sources:Default:ConnectionString", Connection(databasePath))
                .ConfigureServices(services => services.AddKoan())
                .Start(TestContext.Current.CancellationToken);

            var connector = host.Services.GetRequiredService<DuckDbConnector>();
            var route = connector.ResolveRoute(Connection(databasePath), "Default");
            route.Local!.EnsureDirectory(isFile: true);

            // Create the file before opening ReadOnly (ReadOnly refuses missing files without creating on disk).
            await using (await connector.Open(route, ConnectionUse.Dedicated, TestContext.Current.CancellationToken)) { }

            var calls = 0;
            connector.OnOpen(route, (_, _) =>
            {
                calls++;
                return ValueTask.CompletedTask;
            });

            await using (await connector.Open(route, ConnectionUse.Dedicated, TestContext.Current.CancellationToken)) { }
            await using (await connector.Open(route, ConnectionUse.Shared, TestContext.Current.CancellationToken)) { }
            await using (await connector.Open(route, ConnectionUse.ReadOnly, TestContext.Current.CancellationToken)) { }

            calls.Should().Be(3);
        }
        finally
        {
            DeleteDb(databasePath);
        }
    }

    private static string Connection(string path) => $"Data Source={path};Pooling=True";

    private static string TempDatabase(string label)
        => Path.Combine(Path.GetTempPath(), $"koan-duckdb-node-{label}-{Guid.CreateVersion7():n}.duckdb");

    private static void DeleteDb(string path)
    {
        foreach (var file in new[] { path, path + ".wal" })
            if (File.Exists(file))
                try { File.Delete(file); } catch (IOException) { }
    }

    [ProviderPriority(100)]
    private sealed class HigherPriorityAdapter : Koan.Data.Abstractions.Stores.IDataStoreFactory
    {
        public string Provider => "node-test";

        public Koan.Data.Abstractions.Stores.StoreProfile Profile { get; } = new();

        public Koan.Data.Abstractions.Stores.IDataStore<TEntity, TKey> Create<TEntity, TKey>(
            IServiceProvider services,
            Koan.Data.Abstractions.Stores.IDataStoreBinding binding)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
            => throw new NotSupportedException("Selection-only test adapter does not create stores.");

        public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new();
    }
}
