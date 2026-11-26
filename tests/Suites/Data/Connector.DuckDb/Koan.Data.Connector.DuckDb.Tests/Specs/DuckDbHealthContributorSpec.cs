using Koan.Core;
using Koan.Core.Observability.Health;
using Koan.Data.Abstractions.Naming;
using Koan.Core.Services;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.DuckDb.Tests.Specs;

/// <summary>DuckDB readiness follows runtime participation and probes the same routed source as Entity operations.</summary>
public sealed class DuckDbHealthContributorSpec
{
    public sealed class HealthRecord : Entity
    {
        public string Value { get; set; } = "";
    }

    [DataAdapter("duckdb")]
    public sealed class ExplicitDuckDbRecord : Entity
    {
        public string Value { get; set; } = "";
    }

    [Fact]
    public async Task Available_but_unelected_duckdb_is_non_critical_and_does_not_touch_disk()
    {
        var databasePath = TempDatabase("inactive");
        await using var host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:DuckDb:ConnectionString", Connection(databasePath))
            .ConfigureServices(services =>
            {
                services.AddKoan();
                services.AddSingleton<IDataAdapterFactory, HigherPriorityAdapter>();
            })
            .StartAsync();

        var contributor = DuckDbHealth(host.Services);
        var report = await contributor.Check();

        contributor.IsCritical.Should().BeFalse();
        report.State.Should().Be(HealthState.Unknown);
        File.Exists(databasePath).Should().BeFalse();
    }

    [Fact]
    public async Task Runtime_repository_use_activates_duckdb_but_entity_description_does_not()
    {
        var databasePath = TempDatabase("runtime-participation");
        try
        {
            await using (var host = await KoanIntegrationHost.Configure()
                             .WithSetting("Koan:Environment", "Test")
                             .WithSetting("Koan:Data:DuckDb:ConnectionString", Connection(databasePath))
                             .ConfigureServices(services =>
                             {
                                 services.AddKoan();
                                 services.AddSingleton<IDataAdapterFactory, HigherPriorityAdapter>();
                             })
                             .StartAsync())
            {
                var contributor = DuckDbHealth(host.Services);

                _ = AggregateConfigs.Get<ExplicitDuckDbRecord, string>(host.Services);
                var describedOnly = await contributor.Check();
                describedOnly.State.Should().Be(HealthState.Unknown);
                contributor.IsCritical.Should().BeFalse();
                File.Exists(databasePath).Should().BeFalse();

                var saved = await new ExplicitDuckDbRecord { Value = "selected-at-runtime" }.Save();
                (await ExplicitDuckDbRecord.Get(saved.Id))!.Value.Should().Be("selected-at-runtime");

                var active = await contributor.Check();
                contributor.IsCritical.Should().BeTrue();
                active.State.Should().Be(HealthState.Healthy);
                File.Exists(databasePath).Should().BeTrue();
            }

            File.Delete(databasePath);
        }
        finally
        {
            if (File.Exists(databasePath)) File.Delete(databasePath);
        }
    }

    [Fact]
    public async Task Direct_execution_activates_duckdb_but_session_description_does_not()
    {
        var databasePath = TempDatabase("direct-participation");
        try
        {
            await using (var host = await KoanIntegrationHost.Configure()
                             .WithSetting("Koan:Environment", "Test")
                             .WithSetting("Koan:Data:DuckDb:ConnectionString", Connection(databasePath))
                             .ConfigureServices(services =>
                             {
                                 services.AddKoan();
                                 services.AddSingleton<IDataAdapterFactory, HigherPriorityAdapter>();
                             })
                             .StartAsync())
            {
                var contributor = DuckDbHealth(host.Services);
                var direct = host.Services.GetRequiredService<IDataService>().Direct(adapter: "duckdb");

                (await contributor.Check()).State.Should().Be(HealthState.Unknown);
                contributor.IsCritical.Should().BeFalse();
                File.Exists(databasePath).Should().BeFalse();

                await direct.Execute("CREATE TABLE direct_participation_probe (value TEXT NOT NULL)");

                (await contributor.Check()).State.Should().Be(HealthState.Healthy);
                contributor.IsCritical.Should().BeTrue();
                File.Exists(databasePath).Should().BeTrue();
            }

            File.Delete(databasePath);
        }
        finally
        {
            if (File.Exists(databasePath)) File.Delete(databasePath);
        }
    }

    [Fact]
    public async Task Elected_duckdb_health_is_non_creating_and_then_probes_the_provisioned_default_source()
    {
        var databasePath = TempDatabase("active");
        var fallbackPath = TempDatabase("unused-fallback");
        try
        {
            await using (var host = await KoanIntegrationHost.Configure()
                             .WithSetting("Koan:Environment", "Test")
                             .WithSetting("Koan:Data:Sources:Default:Adapter", "duckdb")
                             .WithSetting("Koan:Data:Sources:Default:ConnectionString", Connection(databasePath))
                             .WithSetting("Koan:Data:DuckDb:ConnectionString", Connection(fallbackPath))
                             .ConfigureServices(services => services.AddKoan())
                             .StartAsync())
            {
                var contributor = DuckDbHealth(host.Services);
                var absent = await contributor.Check();

                contributor.IsCritical.Should().BeTrue();

                // The default route's tables are made at start (ARCH-0142); health only looks, as the NoDdl spec shows.
                absent.State.Should().Be(HealthState.Healthy);
                File.Exists(databasePath).Should().BeTrue("a default route that holds makes its tables at start");
                File.Exists(fallbackPath).Should().BeFalse(
                    "health must inspect the same configured Default source used by repositories");

                var saved = await new HealthRecord { Value = "same-target" }.Save();
                (await HealthRecord.Get(saved.Id))!.Value.Should().Be("same-target");
                (await contributor.Check()).State.Should().Be(HealthState.Healthy);
                File.Exists(databasePath).Should().BeTrue();
                File.Exists(fallbackPath).Should().BeFalse(
                    "repository operations and readiness must agree on the authoritative Default source");

            }

            File.Delete(databasePath);
        }
        finally
        {
            if (File.Exists(databasePath)) File.Delete(databasePath);
            if (File.Exists(fallbackPath)) File.Delete(fallbackPath);
        }
    }

    [Fact]
    public async Task A_fresh_host_with_no_ddl_is_ready_without_creating_the_database()
    {
        var databasePath = TempDatabase("no-ddl-fresh");
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSetting("Koan:Environment", "Test")
                .WithSetting("Koan:Data:Sources:Default:Adapter", "duckdb")
                .WithSetting("Koan:Data:Sources:Default:ConnectionString", Connection(databasePath))
                .WithSetting("Koan:Data:DuckDb:DdlPolicy", "NoDdl")
                .ConfigureServices(services => services.AddKoan())
                .StartAsync();

            var contributor = DuckDbHealth(host.Services);
            (await contributor.Check()).State.Should().Be(HealthState.Healthy, "an unprovisioned managed store is not a fault");
            File.Exists(databasePath).Should().BeFalse("health is an observation, not a provisioning path");
        }
        finally
        {
            if (File.Exists(databasePath)) File.Delete(databasePath);
        }
    }

    [Fact]
    public async Task Configured_named_duckdb_source_stays_inactive_until_selected_then_probes_its_own_database()
    {
        var databasePath = TempDatabase("archive");
        var fallbackPath = TempDatabase("named-unused-fallback");
        try
        {
            await using (var host = await KoanIntegrationHost.Configure()
                             .WithSetting("Koan:Environment", "Test")
                             .WithSetting("Koan:Data:Sources:Archive:Adapter", "duckdb")
                             .WithSetting("Koan:Data:Sources:Archive:ConnectionString", Connection(databasePath))
                             .WithSetting("Koan:Data:DuckDb:ConnectionString", Connection(fallbackPath))
                             .ConfigureServices(services =>
                             {
                                 services.AddKoan();
                                 services.AddSingleton<IDataAdapterFactory, HigherPriorityAdapter>();
                             })
                             .StartAsync())
            {
                var contributor = DuckDbHealth(host.Services);
                var available = await contributor.Check();

                contributor.IsCritical.Should().BeFalse();
                available.State.Should().Be(HealthState.Unknown);
                File.Exists(databasePath).Should().BeFalse();
                File.Exists(fallbackPath).Should().BeFalse();

                using (EntityContext.Source("Archive"))
                {
                    await new HealthRecord { Value = "selected" }.Save();
                }

                var active = await contributor.Check();

                contributor.IsCritical.Should().BeTrue();
                active.State.Should().Be(HealthState.Healthy);
                File.Exists(databasePath).Should().BeTrue();
                File.Exists(fallbackPath).Should().BeFalse();
            }

            File.Delete(databasePath);
        }
        finally
        {
            if (File.Exists(databasePath)) File.Delete(databasePath);
            if (File.Exists(fallbackPath)) File.Delete(fallbackPath);
        }
    }

    [Fact]
    public async Task Selected_duckdb_reports_unhealthy_when_its_database_directory_is_a_file()
    {
        var occupiedPath = TempDatabase("occupied-parent");
        await File.WriteAllTextAsync(occupiedPath, "not-a-directory");
        var databasePath = Path.Combine(occupiedPath, "health.db");
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSetting("Koan:Environment", "Test")
                .WithSetting("Koan:Data:Sources:Default:Adapter", "duckdb")
                .WithSetting("Koan:Data:Sources:Default:ConnectionString", Connection(databasePath))
                .ConfigureServices(services => services.AddKoan())
                .StartAsync();

            var contributor = DuckDbHealth(host.Services);
            var report = await contributor.Check();

            contributor.IsCritical.Should().BeTrue();
            report.State.Should().Be(HealthState.Unhealthy);
            report.Description.Should().Be("An active Data source is unavailable");
        }
        finally
        {
            if (File.Exists(occupiedPath)) File.Delete(occupiedPath);
        }
    }

    [Fact]
    public async Task Readiness_probes_every_active_source_and_attributes_the_failure()
    {
        var healthyPath = TempDatabase("multi-source-healthy");
        var occupiedPath = TempDatabase("multi-source-occupied-parent");
        await File.WriteAllTextAsync(occupiedPath, "not-a-directory");
        var brokenPath = Path.Combine(occupiedPath, "health.db");

        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSetting("Koan:Environment", "Test")
                .WithSetting("Koan:Data:Sources:Default:Adapter", "duckdb")
                .WithSetting("Koan:Data:Sources:Default:ConnectionString", Connection(healthyPath))
                .WithSetting("Koan:Data:Sources:ZArchive:Adapter", "duckdb")
                .WithSetting("Koan:Data:Sources:ZArchive:ConnectionString", Connection(brokenPath))
                .ConfigureServices(services => services.AddKoan())
                .StartAsync();

            using (EntityContext.Source("ZArchive"))
            {
                _ = host.Services
                    .GetRequiredService<IDataService>()
                    .GetRepository<HealthRecord, string>();
            }

            await new HealthRecord { Value = "healthy-default" }.Save();

            var report = await DuckDbHealth(host.Services).Check();

            report.State.Should().Be(HealthState.Unhealthy);
            report.Data.Should().NotContainKey("failedSource", "public health output identifies the redacted route decision instead");
            report.Data.Should().ContainKey("failedDecision").WhoseValue.Should().NotBeNull();
            File.Exists(healthyPath).Should().BeTrue(
                "the healthy source sorts first and must be probed before the later failing source");
        }
        finally
        {
            if (File.Exists(healthyPath)) File.Delete(healthyPath);
            if (File.Exists(occupiedPath)) File.Delete(occupiedPath);
        }
    }

    private static IHealthContributor DuckDbHealth(IServiceProvider services)
        => services.GetServices<IHealthContributor>().Single(contributor => contributor.Name == "data:duckdb");

    private static string Connection(string path) => $"Data Source={path};Pooling=True";
    private static string TempDatabase(string label)
        => Path.Combine(Path.GetTempPath(), $"koan-duckdb-health-{label}-{Guid.CreateVersion7():n}.db");

    [ProviderPriority(100)]
    private sealed class HigherPriorityAdapter : IDataAdapterFactory
    {
        public string Provider => "health-test";
        public IDataRepository<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider sp, string source = "Default")
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
            => throw new NotSupportedException("The selection-only health adapter does not create repositories.");

        public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new();
    }
}
