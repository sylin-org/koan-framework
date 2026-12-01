using System.ComponentModel.DataAnnotations.Schema;
using System.Reflection;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Routing;
using Koan.Data.Core.Scope;
using Koan.Data.Cutover.Options;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.Cutover.CrossProvider.Tests;

/// <summary>
/// DATA-0183 (06 section 4, 07): Container-lane cross-provider cutover from SQLite (Columns, External, read-only) to
/// PostgreSQL and MongoDB (<c>Layout=Document</c>, <c>ReadOnly=false</c>), plus verification refusal when a source
/// <c>created_utc</c> carries 7 fractional digits that MongoDB truncates to milliseconds.
/// </summary>
public sealed class ColumnsToDocumentCrossProviderSpec(CrossDatabaseFixture databases)
{
    private const string PostgresTarget = "PostgresDocTarget";
    private const string MongoTarget = "MongoDocTarget";
    private const string PostgresSchema = "koan_columns_cutover_spec";
    private const string MongoDatabase = "koan_columns_cutover";
    private const string SubMsPostgresSchema = "koan_columns_cutover_subms_spec";
    private const string SubMsMongoDatabase = "koan_columns_cutover_subms";

    public enum CrossCustomerTier
    {
        Free = 0,
        Silver = 1,
        Gold = 2
    }

    [Storage(Name = "customers", Layout = StorageLayout.Columns, ReadOnly = true)]
    private sealed class CrossProviderColumnsCustomer : Entity
    {
        public string DisplayName { get; set; } = "";
        public CrossCustomerTier Tier { get; set; }
        [Column("bal_cents")] public long? Balance { get; set; }
        public DateTime CreatedUtc { get; set; }
        public List<string> Tags { get; set; } = [];
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sqlite_columns_external_cuts_over_to_Postgres_and_Mongo_preserving_seed_literals()
    {
        var paths = CrossPaths.Create();
        await SpecStores.Drop(databases, PostgresSchema, MongoDatabase);
        try
        {
            await SeedLegacyAsync(paths.Legacy, "2024-03-01 10:15:00.5");

            await using var host = await BootAsync(paths, PostgresSchema, MongoDatabase);
            AppHost.Current = host.Services;

            var toPostgres = await Koan.Data.Core.Data.Source(PostgresTarget).PromoteToDefault().Run(Ct);
            toPostgres.Previous.Adapter.Should().Be("sqlite");
            toPostgres.Active.Adapter.Should().Be("postgres");
            toPostgres.Entities.Should().ContainSingle(e => e.Count == 2);
            toPostgres.AcknowledgedContainers.Should().Contain("__EFMigrationsHistory");
            toPostgres.AcknowledgedColumns.Should().Contain("customers.legacy_flag");
            await AssertSeedLiteralsAsync();

            var toMongo = await Koan.Data.Core.Data.Source(MongoTarget).PromoteToDefault().Run(Ct);
            toMongo.Previous.Adapter.Should().Be("postgres");
            toMongo.Active.Adapter.Should().Be("mongo");
            toMongo.Entities.Should().ContainSingle(e => e.Count == 2);
            await AssertSeedLiteralsAsync();

            var c2 = (await CrossProviderColumnsCustomer.Get("C-002", Ct))!;
            c2.Balance = 99L;
            await c2.Save(Ct);
            (await CrossProviderColumnsCustomer.Get("C-002", Ct))!.Balance.Should().Be(99L);
        }
        finally
        {
            AppHost.Current = null;
            TestHooks.ResetDataConfigs();
            SqliteConnection.ClearAllPools();
            paths.Delete();
            await SpecStores.Drop(databases, PostgresSchema, MongoDatabase);
        }
    }

    [Fact]
    public async Task Mongo_verification_refuses_activation_when_created_utc_has_seven_fractional_digits()
    {
        var paths = CrossPaths.Create();
        await SpecStores.Drop(databases, SubMsPostgresSchema, SubMsMongoDatabase);
        try
        {
            await SeedLegacyAsync(paths.Legacy, "2024-03-01 10:15:00.1234567");

            await using var host = await BootAsync(paths, SubMsPostgresSchema, SubMsMongoDatabase);
            AppHost.Current = host.Services;

            var transition = Koan.Data.Core.Data.Source(MongoTarget).PromoteToDefault();
            Func<Task> run = () => transition.Run(Ct);
            var failure = await run.Should().ThrowAsync<DefaultRouteTransitionException>();
            failure.Which.TargetMayContainData.Should().BeTrue();
            failure.Which.InnerException.Should().BeOfType<InvalidDataException>()
                .Which.Message.Should().Contain("differs by identity, runtime type, or logical value");

            host.Services.GetRequiredService<DefaultDataRouteAuthority>().Current.Source.Should().Be("Default");
        }
        finally
        {
            AppHost.Current = null;
            TestHooks.ResetDataConfigs();
            SqliteConnection.ClearAllPools();
            paths.Delete();
            await SpecStores.Drop(databases, SubMsPostgresSchema, SubMsMongoDatabase);
        }
    }

    private static async Task AssertSeedLiteralsAsync()
    {
        var c1 = await CrossProviderColumnsCustomer.Get("C-001", Ct);
        c1.Should().NotBeNull();
        c1!.DisplayName.Should().Be("Ada Lovelace");
        c1.Tier.Should().Be(CrossCustomerTier.Gold);
        c1.Balance.Should().Be(150000L);
        c1.CreatedUtc.Should().Be(new DateTime(2024, 3, 1, 10, 15, 0, 500));
        c1.Tags.Should().Equal("vip", "early");

        var c2 = await CrossProviderColumnsCustomer.Get("C-002", Ct);
        c2.Should().NotBeNull();
        c2!.DisplayName.Should().Be("Grace Hopper");
        c2.Tier.Should().Be(CrossCustomerTier.Free);
        c2.Balance.Should().BeNull();
        c2.CreatedUtc.Should().Be(new DateTime(2023, 11, 20, 8, 0, 0));
        c2.Tags.Should().BeEmpty();
    }

    private Task<IntegrationHost> BootAsync(CrossPaths paths, string postgresSchema, string mongoDatabase)
        => KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
                ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
                ["Koan:Data:Sources:Default:ConnectionString"] = $"Data Source={paths.Legacy};Pooling=False",
                ["Koan:Data:Sources:Default:StorageLifecycle"] = "External",
                ["Koan:Data:Sources:Default:Access"] = "ReadWrite",
                [$"Koan:Data:Sources:{PostgresTarget}:Adapter"] = "postgres",
                [$"Koan:Data:Sources:{PostgresTarget}:ConnectionString"] = databases.PostgresConnectionString,
                [$"Koan:Data:Sources:{PostgresTarget}:SearchPath"] = postgresSchema,
                [$"Koan:Data:Sources:{PostgresTarget}:StorageLifecycle"] = "Managed",
                [$"Koan:Data:Sources:{PostgresTarget}:Access"] = "ReadWrite",
                [$"Koan:Data:Sources:{PostgresTarget}:Layout"] = "Document",
                [$"Koan:Data:Sources:{PostgresTarget}:ReadOnly"] = "false",
                [$"Koan:Data:Sources:{MongoTarget}:Adapter"] = "mongo",
                [$"Koan:Data:Sources:{MongoTarget}:ConnectionString"] = databases.MongoConnectionString,
                [$"Koan:Data:Sources:{MongoTarget}:Database"] = mongoDatabase,
                [$"Koan:Data:Sources:{MongoTarget}:StorageLifecycle"] = "Managed",
                [$"Koan:Data:Sources:{MongoTarget}:Access"] = "ReadWrite",
                [$"Koan:Data:Sources:{MongoTarget}:Layout"] = "Document",
                [$"Koan:Data:Sources:{MongoTarget}:ReadOnly"] = "false",
                ["Koan:Data:Postgres:Readiness:EnableReadinessGating"] = "false",
                ["Koan:Data:Route:StatePath"] = paths.State,
                ["Koan:Data:Cutover:WriterOwnership"] =
                    CutoverWriterOwnership.HostExclusiveOrExternallyQuiesced.ToString(),
                ["Koan:Data:Cutover:AcknowledgedSourceContainers:0"] = "__EFMigrationsHistory",
                ["Koan:Data:Cutover:AcknowledgedUnmappedColumns:0"] = "customers.legacy_flag"
            })
            .ConfigureServices(services =>
            {
                services.AddKoan();
                // Isolate the manifest to CrossProviderColumnsCustomer without touching Koan.Data.Core's IVT list.
                var manifestType = typeof(IDataService).Assembly.GetType("Koan.Data.Core.Composition.DataApplicationManifest")!;
                var existing = services.LastOrDefault(d => d.ServiceType == manifestType);
                if (existing is not null) services.Remove(existing);
                services.AddSingleton(manifestType, sp => Activator.CreateInstance(
                    manifestType,
                    BindingFlags.Instance | BindingFlags.NonPublic,
                    binder: null,
                    args:
                    [
                        sp,
                        sp.GetRequiredService<DataScopePlan>(),
                        sp.GetRequiredService<IFieldTransformInspector>(),
                        sp.GetServices<IReadFilterContributor>(),
                        new[] { typeof(CrossProviderColumnsCustomer) }
                    ],
                    culture: null)!);
            })
            .StartAsync(Ct);

    private static async Task SeedLegacyAsync(string dbPath, string c1CreatedUtc)
    {
        await using var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        await conn.OpenAsync(Ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            CREATE TABLE "__EFMigrationsHistory" ("MigrationId" TEXT NOT NULL PRIMARY KEY, "ProductVersion" TEXT NOT NULL);
            INSERT INTO "__EFMigrationsHistory" VALUES ('20240101000000_Init', '8.0.0');
            CREATE TABLE "customers" (
              "customer_no"  TEXT NOT NULL PRIMARY KEY,
              "display_name" TEXT NOT NULL,
              "tier"         INTEGER NOT NULL,
              "bal_cents"    INTEGER NULL,
              "created_utc"  TEXT NOT NULL,
              "tags"         TEXT NULL,
              "legacy_flag"  INTEGER NULL);
            INSERT INTO "customers" VALUES ('C-001','Ada Lovelace',2,150000,'{c1CreatedUtc}','["vip","early"]',1);
            INSERT INTO "customers" VALUES ('C-002','Grace Hopper',0,NULL,'2023-11-20 08:00:00','[]',NULL);
            """;
        await cmd.ExecuteNonQueryAsync(Ct);
    }

    private sealed record CrossPaths(string Root, string Legacy, string State)
    {
        internal static CrossPaths Create()
        {
            var root = Path.Combine(Path.GetTempPath(), "koan-columns-crossprovider", Guid.CreateVersion7().ToString("n"));
            Directory.CreateDirectory(root);
            return new CrossPaths(
                root,
                Path.Combine(root, "legacy.db"),
                Path.Combine(root, "control", "active-route.json"));
        }

        internal void Delete()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch { }
        }
    }
}
