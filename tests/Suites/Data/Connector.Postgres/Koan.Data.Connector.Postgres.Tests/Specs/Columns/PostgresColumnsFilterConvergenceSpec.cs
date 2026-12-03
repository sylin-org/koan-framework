using Microsoft.Extensions.DependencyInjection;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core.Routing;
using Npgsql;

namespace Koan.Data.Connector.Postgres.Tests.Specs.Columns;

/// <summary>
/// Postgres derivation of <see cref="FilterConvergence"/> under <c>Default:Layout=Columns</c> and
/// <c>StorageLifecycle=External</c> over pre-existing raw <c>jsonb</c>/<c>integer</c> tables.
/// </summary>
public sealed class PostgresColumnsFilterConvergenceSpec(PostgresFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<PostgresFixture>(fixture, output)
{
    [Fact(DisplayName = "Postgres Columns: every filter converges with the in-memory oracle over raw tables")]
    public async Task Columns_adapter_converges_with_oracle_across_raw_tables()
    {
        RequireBackingStore();

        await using var host = await Boot(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Data:Sources:Default:Layout"] = nameof(StorageLayout.Columns),
            ["Koan:Data:Sources:Default:StorageLifecycle"] = "External"
        });

        var widgetTable = host.Services.GetRequiredService<DataProviderCatalog>().Find("postgres")!.ResolveStorage(typeof(ConvergenceWidget), null, host.Services);
        var probeTable = host.Services.GetRequiredService<DataProviderCatalog>().Find("postgres")!.ResolveStorage(typeof(HasContainsProbe), null, host.Services);

        await using (var conn = new NpgsqlConnection(Fixture.ConnectionString))
        {
            await conn.OpenAsync(TestContext.Current.CancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                DROP TABLE IF EXISTS "{widgetTable}";
                CREATE TABLE "{widgetTable}" (
                    "id" text PRIMARY KEY,
                    "name" text NOT NULL,
                    "level" integer NOT NULL,
                    "score" integer NULL,
                    "tier" integer NOT NULL,
                    "tags" jsonb NOT NULL
                );
                DROP TABLE IF EXISTS "{probeTable}";
                CREATE TABLE "{probeTable}" (
                    "id" text PRIMARY KEY,
                    "name" text NOT NULL,
                    "ingredients" jsonb NULL
                );
                """;
            await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await FilterConvergence.AssertPushesDown(host.Services);

        await using var verify = new NpgsqlConnection(Fixture.ConnectionString);
        await verify.OpenAsync(TestContext.Current.CancellationToken);
        await using var check = verify.CreateCommand();
        check.CommandText = """
            SELECT COUNT(*)
            FROM information_schema.columns
            WHERE table_schema = 'public' AND table_name = @table AND column_name = 'Json'
            """;
        check.Parameters.AddWithValue("table", widgetTable);
        Convert.ToInt64(await check.ExecuteScalarAsync(TestContext.Current.CancellationToken))
            .Should().Be(0L, "Columns layout must never add a Json document column");
    }
}
