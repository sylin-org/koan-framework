using System.ComponentModel.DataAnnotations.Schema;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Diagnostics;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Core.Composition;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Routing;
using Koan.Data.Core.Scope;
using Koan.Data.Cutover.Options;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Koan.Data.Cutover.Tests;

/// <summary>
/// DATA-0183 (06 section 3, 07): Docker-free proof of SQLite (Columns, External, read-only Entity) to SQLite
/// (Document, Managed, ReadWrite, ReadOnly=false) cutover — read-only refusal on legacy, inventory/unmapped-column
/// blockers, acknowledgement unblocking, exact literal equivalence against raw SQLite seed after restart, writable
/// target with <c>writable-source-setting</c> fact, untouched legacy file, Columns target block, and key-type block.
/// </summary>
public sealed class ColumnsSourceCutoverSpec
{
    private const string NextSource = "Next";

    public enum CustomerTier
    {
        Free = 0,
        Silver = 1,
        Gold = 2
    }

    [Storage(Name = "customers", Layout = StorageLayout.Columns, ReadOnly = true)]
    private sealed class CutoverCustomer : Entity
    {
        public string DisplayName { get; set; } = "";
        public CustomerTier Tier { get; set; }
        [Column("bal_cents")] public long? Balance { get; set; }
        public DateTime CreatedUtc { get; set; }
        public List<string> Tags { get; set; } = [];
    }

    [Storage(Name = "customers", Layout = StorageLayout.Columns)]
    private sealed class CutoverLongKeyCustomer : Entity<long>
    {
        public string DisplayName { get; set; } = "";
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Columns_source_cutover_proves_read_only_acknowledgements_literal_equivalence_and_untouched_legacy()
    {
        var paths = CutoverPaths.Create();
        try
        {
            await SeedLegacyAsync(paths.Legacy);
            var legacySchemaBefore = await SnapshotSchemaAsync(paths.Legacy);
            var legacyRowsBefore = await SnapshotCustomerRowsAsync(paths.Legacy);

            // 1-2. Without acknowledgements: read-only Entity refuses writes on Legacy; Plan blocks on
            // __EFMigrationsHistory (source-inventory) and customers.legacy_flag (columns-unmapped), with no mapping blocker.
            await using (var unackHost = await BootAsync(paths, acknowledge: false))
            {
                AppHost.Current = unackHost.Services;

                var write = async () => await new CutoverCustomer
                {
                    Id = "C-003",
                    DisplayName = "Blocked",
                    CreatedUtc = new DateTime(2024, 1, 1, 0, 0, 0)
                }.Save(Ct);
                var readOnlyEx = await write.Should().ThrowAsync<StorageReadOnlyException>();
                readOnlyEx.Which.ReasonCode.Should().Be(StoragePolicyCodes.ReadOnlyEntity);
                (await CountCustomersAsync(paths.Legacy)).Should().Be(2);

                var plan = await Koan.Data.Core.Data.Source(NextSource).PromoteToDefault().Plan(Ct);
                plan.CanRun.Should().BeFalse();
                plan.Blockers.Should().Contain(b => b.Code == "koan.data.cutover.source-inventory" && b.Subject.Contains("__EFMigrationsHistory"));
                plan.Blockers.Should().Contain(b => b.Code == "koan.data.cutover.columns-unmapped" && b.Reason.Contains("customers.legacy_flag"));
                plan.Blockers.Should().NotContain(b => b.Code == "koan.data.cutover.mapping");

                AppHost.Current = null;
                TestHooks.ResetDataConfigs();
            }

            // 3-4. With both acknowledgements: Plan has zero blockers and Run produces a verified receipt.
            await using (var cutoverHost = await BootAsync(paths, acknowledge: true))
            {
                AppHost.Current = cutoverHost.Services;

                var transition = Koan.Data.Core.Data.Source(NextSource).PromoteToDefault();
                var plan = await transition.Plan(Ct);
                plan.CanRun.Should().BeTrue();
                plan.Blockers.Should().BeEmpty();
                plan.AcknowledgedContainers.Should().Contain("__EFMigrationsHistory");
                plan.AcknowledgedColumns.Should().Contain("customers.legacy_flag");

                var receipt = await transition.Run(Ct);
                receipt.Active.Source.Should().BeEquivalentTo(NextSource);
                receipt.Entities.Should().ContainSingle(e => e.Count == 2);
                receipt.AcknowledgedContainers.Should().Contain("__EFMigrationsHistory");
                receipt.AcknowledgedColumns.Should().Contain("customers.legacy_flag");

                AppHost.Current = null;
                TestHooks.ResetDataConfigs();
            }

            // 5-8. After restart against the same settings (Default resolves to Next): literal values match raw seed,
            // target is writable with writable-source-setting fact, target holds Id+Json document table, legacy is untouched.
            await using (var restarted = await BootAsync(paths, acknowledge: true))
            {
                AppHost.Current = restarted.Services;

                var c1 = await CutoverCustomer.Get("C-001", Ct);
                c1.Should().NotBeNull();
                c1!.DisplayName.Should().Be("Ada Lovelace");
                c1.Tier.Should().Be(CustomerTier.Gold);
                c1.Balance.Should().Be(150000L);
                c1.CreatedUtc.Should().Be(new DateTime(2024, 3, 1, 10, 15, 0, 500));
                c1.Tags.Should().Equal("vip", "early");

                var c2 = await CutoverCustomer.Get("C-002", Ct);
                c2.Should().NotBeNull();
                c2!.DisplayName.Should().Be("Grace Hopper");
                c2.Tier.Should().Be(CustomerTier.Free);
                c2.Balance.Should().BeNull();
                c2.CreatedUtc.Should().Be(new DateTime(2023, 11, 20, 8, 0, 0));
                c2.Tags.Should().BeEmpty();

                c2.Balance = 42L;
                await c2.Save(Ct);
                (await CutoverCustomer.Get("C-002", Ct))!.Balance.Should().Be(42L);

                var facts = restarted.Services.GetRequiredService<IKoanRuntimeFacts>().Current.Facts;
                facts.Should().Contain(f =>
                    f.Code == StoragePolicyCodes.ReadOnlyFact
                    && f.ReasonCode == StoragePolicyCodes.WritableSource
                    && f.Subject == $"storage:{typeof(CutoverCustomer).FullName}@{NextSource}");

                var nextColumns = await TableColumnsAsync(paths.Next, "customers");
                nextColumns.Should().Equal("Id", "Json");

                var legacySchemaAfter = await SnapshotSchemaAsync(paths.Legacy);
                var legacyRowsAfter = await SnapshotCustomerRowsAsync(paths.Legacy);
                legacySchemaAfter.Should().Equal(legacySchemaBefore);
                legacyRowsAfter.Should().Equal(legacyRowsBefore);
                legacySchemaAfter.Should().NotContain(entry => entry.StartsWith("__koan_store|", StringComparison.Ordinal));
            }
        }
        finally
        {
            AppHost.Current = null;
            TestHooks.ResetDataConfigs();
            SqliteConnection.ClearAllPools();
            paths.Delete();
        }
    }

    [Fact]
    public async Task Columns_target_and_non_string_key_root_are_blocked()
    {
        var paths = CutoverPaths.Create();
        try
        {
            await SeedLegacyAsync(paths.Legacy);

            // 9. A Columns target is blocked with koan.data.cutover.columns-target.
            await using (var columnsTargetHost = await BootAsync(
                             paths,
                             acknowledge: true,
                             extraSettings: new Dictionary<string, string?>
                             {
                                 [$"Koan:Data:Sources:{NextSource}:Layout"] = "Columns"
                             }))
            {
                AppHost.Current = columnsTargetHost.Services;

                var plan = await Koan.Data.Core.Data.Source(NextSource).PromoteToDefault().Plan(Ct);
                plan.CanRun.Should().BeFalse();
                plan.Blockers.Should().Contain(b => b.Code == "koan.data.cutover.columns-target");

                AppHost.Current = null;
                TestHooks.ResetDataConfigs();
            }

            // 10. Non-string key root still emits koan.data.cutover.key-unsupported.
            await using (var longKeyHost = await BootAsync(
                             paths,
                             acknowledge: true,
                             manifestTypes: [typeof(CutoverCustomer), typeof(CutoverLongKeyCustomer)]))
            {
                AppHost.Current = longKeyHost.Services;

                var plan = await Koan.Data.Core.Data.Source(NextSource).PromoteToDefault().Plan(Ct);
                plan.CanRun.Should().BeFalse();
                var expectedSubject = $"{typeof(CutoverLongKeyCustomer).Assembly.GetName().Name}:{typeof(CutoverLongKeyCustomer).FullName}";
                plan.Blockers.Should().Contain(b =>
                    b.Code == "koan.data.cutover.key-unsupported"
                    && b.Subject == expectedSubject);
            }
        }
        finally
        {
            AppHost.Current = null;
            TestHooks.ResetDataConfigs();
            SqliteConnection.ClearAllPools();
            paths.Delete();
        }
    }

    private static Task<IntegrationHost> BootAsync(
        CutoverPaths paths,
        bool acknowledge,
        IReadOnlyDictionary<string, string?>? extraSettings = null,
        Type[]? manifestTypes = null)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Environment"] = "Test",
            ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
            ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
            ["Koan:Data:Sources:Default:ConnectionString"] = $"Data Source={paths.Legacy};Pooling=False",
            ["Koan:Data:Sources:Default:StorageLifecycle"] = "External",
            ["Koan:Data:Sources:Default:Access"] = "ReadWrite",
            [$"Koan:Data:Sources:{NextSource}:Adapter"] = "sqlite",
            [$"Koan:Data:Sources:{NextSource}:ConnectionString"] = $"Data Source={paths.Next};Pooling=False",
            [$"Koan:Data:Sources:{NextSource}:StorageLifecycle"] = "Managed",
            [$"Koan:Data:Sources:{NextSource}:Access"] = "ReadWrite",
            [$"Koan:Data:Sources:{NextSource}:Layout"] = "Document",
            [$"Koan:Data:Sources:{NextSource}:ReadOnly"] = "false",
            ["Koan:Data:Route:StatePath"] = paths.State,
            ["Koan:Data:Cutover:WriterOwnership"] =
                CutoverWriterOwnership.HostExclusiveOrExternallyQuiesced.ToString(),
        };

        if (acknowledge)
        {
            settings["Koan:Data:Cutover:AcknowledgedSourceContainers:0"] = "__EFMigrationsHistory";
            settings["Koan:Data:Cutover:AcknowledgedUnmappedColumns:0"] = "customers.legacy_flag";
        }

        if (extraSettings is not null)
        {
            foreach (var (key, value) in extraSettings)
            {
                settings[key] = value;
            }
        }

        var roots = manifestTypes ?? [typeof(CutoverCustomer)];
        return KoanIntegrationHost.Configure()
            .WithSettings(settings)
            .ConfigureServices(services =>
            {
                services.AddKoan();
                services.RemoveAll<DataApplicationManifest>();
                services.AddSingleton(sp => new DataApplicationManifest(
                    sp,
                    sp.GetRequiredService<DataScopePlan>(),
                    sp.GetRequiredService<IFieldTransformInspector>(),
                    sp.GetServices<IReadFilterContributor>(),
                    roots));
            })
            .StartAsync(Ct);
    }

    private static async Task SeedLegacyAsync(string dbPath)
    {
        await using var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        await conn.OpenAsync(Ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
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
            CREATE TRIGGER "customers_audit" AFTER UPDATE ON "customers" BEGIN SELECT 1; END;
            INSERT INTO "customers" VALUES ('C-001','Ada Lovelace',2,150000,'2024-03-01 10:15:00.5','["vip","early"]',1);
            INSERT INTO "customers" VALUES ('C-002','Grace Hopper',0,NULL,'2023-11-20 08:00:00','[]',NULL);
            """;
        await cmd.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<long> CountCustomersAsync(string dbPath)
    {
        await using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly;Pooling=False");
        await conn.OpenAsync(Ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM \"customers\"";
        return (long)(await cmd.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<string[]> TableColumnsAsync(string dbPath, string table)
    {
        await using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly;Pooling=False");
        await conn.OpenAsync(Ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{table}\")";
        var cols = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            cols.Add(reader.GetString(1));
        }
        return cols.ToArray();
    }

    private static async Task<string[]> SnapshotSchemaAsync(string dbPath)
    {
        await using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly;Pooling=False");
        await conn.OpenAsync(Ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name, sql FROM sqlite_master ORDER BY name";
        var entries = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            entries.Add($"{reader.GetString(0)}|{(reader.IsDBNull(1) ? "" : reader.GetString(1))}");
        }
        return entries.ToArray();
    }

    private static async Task<string[]> SnapshotCustomerRowsAsync(string dbPath)
    {
        await using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly;Pooling=False");
        await conn.OpenAsync(Ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM \"customers\" ORDER BY \"customer_no\"";
        var rows = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            var values = new string[reader.FieldCount];
            for (var i = 0; i < reader.FieldCount; i++)
            {
                values[i] = reader.IsDBNull(i) ? "<NULL>" : Convert.ToString(reader.GetValue(i)) ?? "";
            }
            rows.Add(string.Join("|", values));
        }
        return rows.ToArray();
    }

    private sealed record CutoverPaths(string Root, string Legacy, string Next, string State)
    {
        internal static CutoverPaths Create()
        {
            var root = Path.Combine(Path.GetTempPath(), "koan-columns-cutover", Guid.CreateVersion7().ToString("n"));
            Directory.CreateDirectory(root);
            return new CutoverPaths(
                root,
                Path.Combine(root, "legacy.db"),
                Path.Combine(root, "next.db"),
                Path.Combine(root, "control", "active-route.json"));
        }

        internal void Delete()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch { }
        }
    }
}
