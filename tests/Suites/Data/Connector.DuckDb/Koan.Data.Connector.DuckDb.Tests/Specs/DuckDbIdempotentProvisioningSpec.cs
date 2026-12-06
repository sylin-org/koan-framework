using DuckDB.NET.Data;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions.Annotations;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.DuckDb.Tests.Specs;

/// <summary>
/// Decision E: replicas share a DuckDB database, and the orchestrator inspects the catalog before it changes it, outside
/// any lock. Under RL4's stamp-table drift model, an index already created in the catalog without a matching
/// <c>__koan_store</c> stamp (for instance under a differently cased name from an external or legacy writer) is treated
/// as drifted on the first boot (<c>DROP INDEX IF EXISTS</c> + <c>CREATE INDEX IF NOT EXISTS</c> + stamp), and
/// subsequent boots leave the stamped index untouched without dropping or recreating it.
///
/// <para>The mapped entity binds <c>CODE</c> as a top-level column, so its <c>[Index]</c> is a plain column index;
/// document-expression indexes are declined on DuckDB (<c>DuckDbMappedIndexSpec</c>) and never reach CreateIndex.</para>
/// </summary>
public sealed class DuckDbIdempotentProvisioningSpec
{
    private const string Table = "KOAN_DUCKDB_DDL_IDEMPOTENT";
    private const string IndexName = "IX_KOAN_DUCKDB_DDL_IDEMPOTENT_CODE";

    [Fact(DisplayName = "DuckDb: an index already in the catalog that inspection missed is not created twice")]
    public async Task An_index_already_in_the_catalog_that_inspection_missed_is_not_created_twice()
    {
        var ct = TestContext.Current.CancellationToken;
        var reference = NewFile("reference");
        var target = NewFile("target");
        try
        {
            var (createTable, createIndex) = await ProvisionReference(reference, ct);

            // The other writer's index: Koan's own statement, under a name that differs from Koan's only by case.
            var otherName = IndexName.ToLowerInvariant();
            createIndex.Should().Contain(IndexName, "the replayed statement must carry Koan's index name to rename it");
            await using (var raw = await Raw(target, ct))
            {
                await Execute(raw, createTable, ct);
                await Execute(raw, createIndex.Replace(IndexName, otherName, StringComparison.Ordinal), ct);
            }

            var firstBoot = async () => await BootAndSave(target, "first", ct);
            await firstBoot.Should().NotThrowAsync(
                "the index already exists in the catalog, so Koan's CREATE INDEX must be a no-op; without IF NOT EXISTS " +
                "DuckDB refuses it with 'already exists'");

            var (name, oid) = await SingleIndex(target, ct);
            name.Should().Be(IndexName, "RL4 replaces an unstamped drifted index with the canonical name and records its stamp");

            var secondBoot = async () => await BootAndSave(target, "second", ct);
            await secondBoot.Should().NotThrowAsync("a second boot meets the stamped index and must not fail on it");

            var (againName, againOid) = await SingleIndex(target, ct);
            againName.Should().Be(IndexName);
            againOid.Should().Be(oid, "a second boot must not drop and recreate the stamped index");
        }
        finally
        {
            AppHost.Current = null;
            Delete(reference);
            Delete(target);
        }
    }

    /// <summary>Lets Koan provision a fresh database and reads back the exact table and index statements it produced.</summary>
    private static async Task<(string CreateTable, string CreateIndex)> ProvisionReference(string path, CancellationToken ct)
    {
        await BootAndSave(path, "reference", ct);

        await using var raw = await Raw(path, ct);
        string? createTable;
        await using (var command = raw.CreateCommand())
        {
            command.CommandText = "SELECT sql FROM duckdb_tables() WHERE schema_name = 'main' AND table_name = $table";
            command.Parameters.Add(new DuckDBParameter("table", Table));
            createTable = await command.ExecuteScalarAsync(ct) as string;
        }
        createTable.Should().NotBeNullOrWhiteSpace("Koan provisions the mapped entity's table");

        var indexes = await Indexes(raw, ct);
        indexes.Should().ContainSingle(
            "Koan builds the mapped column's [Index] on DuckDB; without it this spec proves nothing about CreateIndex");
        indexes[0].Name.Should().Be(IndexName);
        indexes[0].Sql.Should().NotBeNullOrWhiteSpace();
        return (createTable!, indexes[0].Sql!);
    }

    private static async Task BootAndSave(string path, string id, CancellationToken ct)
    {
        await using var host = await KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
                ["Koan:Data:Sources:Default:Adapter"] = "duckdb",
                ["Koan:Data:Sources:Default:ConnectionString"] = $"Data Source={path};Pooling=True"
            })
            .ConfigureServices(static services => services.AddKoan(koan =>
                koan.Data.Source("Default").Map<IdempotentProbe>(map => map
                    .Container(Table)
                    .Key(item => item.Id).Name("ID")
                    .Property(item => item.Code).Name("CODE"))))
            .Start(ct);
        AppHost.Current = host.Services;
        try
        {
            await new IdempotentProbe { Id = id, Code = id }.Save(ct);
        }
        finally
        {
            AppHost.Current = null;
        }
    }

    private static async Task<(string Name, long Oid)> SingleIndex(string path, CancellationToken ct)
    {
        await using var raw = await Raw(path, ct);
        var indexes = await Indexes(raw, ct);
        indexes.Should().ContainSingle("one index serves the CODE column, whoever created it");
        return (indexes[0].Name, indexes[0].Oid);
    }

    private static async Task<List<(string Name, long Oid, string? Sql)>> Indexes(DuckDBConnection raw, CancellationToken ct)
    {
        var indexes = new List<(string Name, long Oid, string? Sql)>();
        await using var command = raw.CreateCommand();
        command.CommandText = "SELECT index_name, index_oid, sql FROM duckdb_indexes() " +
                              "WHERE schema_name = 'main' AND table_name = $table ORDER BY index_name";
        command.Parameters.Add(new DuckDBParameter("table", Table));
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            indexes.Add((
                reader.GetString(0),
                Convert.ToInt64(reader.GetValue(1)),
                reader.IsDBNull(2) ? null : reader.GetString(2)));
        return indexes;
    }

    private static async Task<DuckDBConnection> Raw(string path, CancellationToken ct)
    {
        var connection = new DuckDBConnection($"Data Source={path}");
        await connection.OpenAsync(ct);
        return connection;
    }

    private static async Task Execute(DuckDBConnection raw, string sql, CancellationToken ct)
    {
        await using var command = raw.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }

    private static string NewFile(string label) =>
        Path.Combine(Path.GetTempPath(), $"koan-duckdb-ddl-{label}-{Guid.CreateVersion7():N}.duckdb");

    private static void Delete(string path)
    {
        foreach (var file in new[] { path, path + ".wal" })
            if (File.Exists(file)) File.Delete(file);
    }

    private sealed class IdempotentProbe : Entity
    {
        [Index(Name = IndexName)]
        public string Code { get; set; } = "";
    }
}
