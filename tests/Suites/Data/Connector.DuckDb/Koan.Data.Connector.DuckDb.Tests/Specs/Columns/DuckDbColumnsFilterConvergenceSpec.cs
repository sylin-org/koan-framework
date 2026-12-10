using Microsoft.Extensions.DependencyInjection;
using DuckDB.NET.Data;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core.Routing;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.DuckDb.Tests.Specs.Columns;

/// <summary>
/// DATA-0183: runs the shared <see cref="FilterConvergence"/> oracle on DuckDB under <c>Default:Layout=Columns</c>
/// and <c>StorageLifecycle=External</c> over raw tables (<c>tier INTEGER</c>, <c>tags JSON</c>).
/// </summary>
public sealed class DuckDbColumnsFilterConvergenceSpec(DuckDbFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<DuckDbFixture>(fixture, output)
{
    [Fact(DisplayName = "DuckDb Columns: every filter converges with the in-memory oracle over raw tables")]
    public async Task Columns_adapter_converges_with_oracle_across_raw_tables()
    {
        RequireBackingStore();

        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-duckdb-cols-conv-{Guid.CreateVersion7():n}.duckdb");
        var cs = $"Data Source={dbPath}";
        try
        {
            await using var host = await Boot(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Data:DuckDb:ConnectionString"] = cs,
                ["Koan:Data:Sources:Default:ConnectionString"] = cs,
                ["Koan:Data:Sources:Default:Layout"] = nameof(StorageLayout.Columns),
                ["Koan:Data:Sources:Default:StorageLifecycle"] = "External"
            });

            var widgetTable = host.Services.GetRequiredService<DataProviderCatalog>().Find("duckdb")!.ResolveStorage(typeof(ConvergenceWidget), null, host.Services);
            var probeTable = host.Services.GetRequiredService<DataProviderCatalog>().Find("duckdb")!.ResolveStorage(typeof(HasContainsProbe), null, host.Services);

            await using (var conn = new DuckDBConnection(cs))
            {
                await conn.OpenAsync(TestContext.Current.CancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"""
                    CREATE TABLE "{widgetTable}" (
                        "id" VARCHAR PRIMARY KEY,
                        "name" VARCHAR NOT NULL,
                        "level" INTEGER NOT NULL,
                        "score" INTEGER,
                        "tier" INTEGER NOT NULL,
                        "tags" JSON NOT NULL
                    );
                    CREATE TABLE "{probeTable}" (
                        "id" VARCHAR PRIMARY KEY,
                        "name" VARCHAR NOT NULL,
                        "ingredients" JSON
                    );
                    """;
                await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }

            await FilterConvergence.AssertPushesDown(host.Services);

            await using var verify = new DuckDBConnection(cs);
            await verify.OpenAsync(TestContext.Current.CancellationToken);
            await using var check = verify.CreateCommand();
            check.CommandText = """
                SELECT COUNT(*)
                FROM information_schema.columns
                WHERE table_schema = 'main' AND table_name = $name AND column_name = 'Json'
                """;
            check.Parameters.Add(new DuckDBParameter("name", widgetTable));
            Convert.ToInt64(await check.ExecuteScalarAsync(TestContext.Current.CancellationToken))
                .Should().Be(0L, "Columns layout must never add a Json document column");
        }
        finally
        {
            foreach (var suffix in new[] { "", ".wal" })
            {
                var p = dbPath + suffix;
                KoanTestFolder.DeleteDatabase(p);
            }
        }
    }
}
