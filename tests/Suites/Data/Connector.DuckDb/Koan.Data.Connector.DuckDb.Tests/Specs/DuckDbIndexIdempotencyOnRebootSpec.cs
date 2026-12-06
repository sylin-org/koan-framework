using DuckDB.NET.Data;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Relational.Orchestration;
using Koan.Testing.Integration;

namespace Koan.Data.Connector.DuckDb.Tests.Specs;

/// <summary>
/// Verifies that DuckDB stamp-tracked index provisioning (<see cref="RelationalStampStore"/>) leaves existing indexes
/// untouched across reboots (identical <c>index_oid</c>), while an unstamped or stale index is rebuilt once and then
/// remains stable on subsequent boots.
/// </summary>
public sealed class DuckDbIndexIdempotencyOnRebootSpec
{
    private const string SourceName = "IndexReboot";

    private const string ScalarTable = "idx_reboot_scalar";
    private const string ScalarIndex = "IX_idx_reboot_scalar_sku";

    private const string CompositeTable = "idx_reboot_composite";
    private const string CompositeIndex = "IX_idx_reboot_composite_cat_sku";

    private const string UniqueTable = "idx_reboot_unique";
    private const string UniqueIndex = "IX_idx_reboot_unique_code";

    private const string DottedTable = "App.Order#v1";
    private const string DottedIndex = "IX_App.Order#v1_ref";

    [Fact(DisplayName = "DuckDb: stamped indexes survive a second boot with zero index rebuilds (same index_oid)")]
    public async Task Two_boots_across_all_index_shapes_never_rebuild_unchanged_indexes()
    {
        var ct = TestContext.Current.CancellationToken;
        var dbPath = NewDbPath("two-boot");
        try
        {
            Dictionary<string, (long Oid, string Sql)> boot1Snapshot;

            // Boot 1: fresh database provisions all mapped index shapes and writes their stamps to __koan_store.
            await using (var host = await Boot(dbPath, ct))
            {
                using var scope = host.Enter();
                await new ScalarColumnsItem { Id = "s-1", Sku = "SKU-1" }.Save(ct);
                await new CompositeColumnsItem { Id = "c-1", Category = "hardware", Sku = "SKU-1" }.Save(ct);
                await new UniqueColumnsItem { Id = "u-1", Code = "CODE-1" }.Save(ct);
                await new DottedColumnsItem { Id = "d-1", Reference = "REF-1" }.Save(ct);
            }

            await using (var raw = await OpenRaw(dbPath, ct))
                boot1Snapshot = await ReadAllIndexes(raw, ct);

            boot1Snapshot.Keys.Should().Contain(
            [
                ScalarIndex,
                CompositeIndex,
                UniqueIndex,
                DottedIndex
            ]);

            // Boot 2: same database must match every stamp in __koan_store with zero index rebuilds.
            Dictionary<string, (long Oid, string Sql)> boot2Snapshot;
            await using (var host = await Boot(dbPath, ct))
            {
                using var scope = host.Enter();
                (await ScalarColumnsItem.All(ct)).Should().ContainSingle();
                (await CompositeColumnsItem.All(ct)).Should().ContainSingle();
                (await UniqueColumnsItem.All(ct)).Should().ContainSingle();
                (await DottedColumnsItem.All(ct)).Should().ContainSingle();
            }

            await using (var raw = await OpenRaw(dbPath, ct))
                boot2Snapshot = await ReadAllIndexes(raw, ct);

            foreach (var (name, first) in boot1Snapshot)
            {
                boot2Snapshot.Should().ContainKey(name);
                boot2Snapshot[name].Oid.Should().Be(
                    first.Oid,
                    $"index '{name}' must keep the same DuckDB index_oid across reboot (zero drop+create)");
            }
        }
        finally
        {
            AppHost.Current = null;
            DeleteDb(dbPath);
        }
    }

    [Fact(DisplayName = "DuckDb: unstamped or stale index triggers a single rebuild then stays stable on next boot")]
    public async Task Unstamped_or_stale_index_rebuilds_once_and_stabilizes()
    {
        var ct = TestContext.Current.CancellationToken;
        var uniqueDbPath = NewDbPath("stale-unique");
        try
        {
            long initialUniqueOid;
            await using (var raw = await OpenRaw(uniqueDbPath, ct))
            {
                await Execute(raw, $"""
                    CREATE TABLE "{UniqueTable}" ("Id" VARCHAR PRIMARY KEY, "Code" VARCHAR);
                    CREATE INDEX "{UniqueIndex}" ON "{UniqueTable}" ("Code");
                    """, ct);
                var initial = await ReadAllIndexes(raw, ct);
                initialUniqueOid = initial[UniqueIndex].Oid;
                initial[UniqueIndex].Sql.ToUpperInvariant().Should().NotContain("CREATE UNIQUE");
            }

            await using (var host = await Boot(uniqueDbPath, ct))
            {
                using var scope = host.Enter();
                await new UniqueColumnsItem { Id = "u-1", Code = "CODE-1" }.Save(ct);
            }

            long rebuiltOid;
            await using (var raw = await OpenRaw(uniqueDbPath, ct))
            {
                var updated = await ReadAllIndexes(raw, ct);
                rebuiltOid = updated[UniqueIndex].Oid;
                rebuiltOid.Should().NotBe(initialUniqueOid);
                updated[UniqueIndex].Sql.ToUpperInvariant().Should().Contain("CREATE UNIQUE");
            }

            await using (var host = await Boot(uniqueDbPath, ct))
            {
                using var scope = host.Enter();
                (await UniqueColumnsItem.All(ct)).Should().ContainSingle();
            }

            await using (var raw = await OpenRaw(uniqueDbPath, ct))
            {
                var afterBoot = await ReadAllIndexes(raw, ct);
                afterBoot[UniqueIndex].Oid.Should().Be(rebuiltOid, "subsequent boot must not rebuild an already stamped index");
            }
        }
        finally
        {
            AppHost.Current = null;
            DeleteDb(uniqueDbPath);
        }
    }

    private static Task<IntegrationHost> Boot(string dbPath, CancellationToken ct) =>
        KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
                [$"Koan:Data:Sources:{SourceName}:Adapter"] = "duckdb",
                [$"Koan:Data:Sources:{SourceName}:ConnectionString"] = $"Data Source={dbPath};Pooling=True"
            })
            .ConfigureServices(static services => services.AddKoan(koan => koan
                .Data.Source(SourceName)
                .Map<ScalarColumnsItem>(map => map
                    .Container(ScalarTable)
                    .Key(item => item.Id).Name("Id")
                    .Property(item => item.Sku).Name("Sku"))
                .Map<CompositeColumnsItem>(map => map
                    .Container(CompositeTable)
                    .Key(item => item.Id).Name("Id")
                    .Property(item => item.Category).Name("Category")
                    .Property(item => item.Sku).Name("Sku"))
                .Map<UniqueColumnsItem>(map => map
                    .Container(UniqueTable)
                    .Key(item => item.Id).Name("Id")
                    .Property(item => item.Code).Name("Code"))
                .Map<DottedColumnsItem>(map => map
                    .Container(DottedTable)
                    .Key(item => item.Id).Name("Id")
                    .Property(item => item.Reference).Name("Reference"))))
            .Start(ct);

    private static async Task<DuckDBConnection> OpenRaw(string dbPath, CancellationToken ct)
    {
        var connection = new DuckDBConnection($"Data Source={dbPath}");
        await connection.OpenAsync(ct);
        return connection;
    }

    private static async Task Execute(DuckDBConnection raw, string sql, CancellationToken ct)
    {
        await using var command = raw.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<Dictionary<string, (long Oid, string Sql)>> ReadAllIndexes(
        DuckDBConnection raw,
        CancellationToken ct)
    {
        var result = new Dictionary<string, (long Oid, string Sql)>(StringComparer.OrdinalIgnoreCase);
        await using var command = raw.CreateCommand();
        command.CommandText = "SELECT index_name, index_oid, sql FROM duckdb_indexes() WHERE schema_name = 'main'";
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var name = reader.GetString(0);
            var oid = Convert.ToInt64(reader.GetValue(1));
            var sql = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
            result[name] = (oid, sql);
        }
        return result;
    }

    private static string NewDbPath(string label) =>
        Path.Combine(Path.GetTempPath(), $"koan-duckdb-idx-{label}-{Guid.CreateVersion7():N}.duckdb");

    private static void DeleteDb(string dbPath)
    {
        foreach (var file in new[] { dbPath, dbPath + ".wal" })
            if (File.Exists(file)) File.Delete(file);
    }

    [DataSource(SourceName)]
    private sealed class ScalarColumnsItem : Entity
    {
        [Index(Name = ScalarIndex)]
        public string Sku { get; set; } = "";
    }

    [DataSource(SourceName)]
    private sealed class CompositeColumnsItem : Entity
    {
        [Index(Name = CompositeIndex, Order = 0)]
        public string Category { get; set; } = "";

        [Index(Name = CompositeIndex, Order = 1)]
        public string Sku { get; set; } = "";
    }

    [DataSource(SourceName)]
    private sealed class UniqueColumnsItem : Entity
    {
        [Index(Name = UniqueIndex, Unique = true)]
        public string Code { get; set; } = "";
    }

    [DataSource(SourceName)]
    private sealed class DottedColumnsItem : Entity
    {
        [Index(Name = DottedIndex)]
        public string Reference { get; set; } = "";
    }
}
