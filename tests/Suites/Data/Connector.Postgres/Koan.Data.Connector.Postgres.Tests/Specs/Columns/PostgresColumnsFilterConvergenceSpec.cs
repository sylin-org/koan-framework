using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Naming;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Data.Core.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Koan.Data.Connector.Postgres.Tests.Specs.Columns;

/// <summary>
/// Postgres derivation of <see cref="FilterConvergence"/> under <c>Default:Layout=Columns</c> and
/// <c>StorageLifecycle=External</c> over pre-existing raw <c>jsonb</c>/<c>integer</c> tables.
/// Uses an isolated schema so it never collides with <see cref="Filtering.PostgresFilterConvergenceSpec"/> (R74).
/// </summary>
public sealed class PostgresColumnsFilterConvergenceSpec(PostgresFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<PostgresFixture>(fixture, output)
{
    [Fact(DisplayName = "Postgres Columns: every filter converges with the in-memory oracle over raw tables")]
    public async Task Columns_adapter_converges_with_oracle_across_raw_tables()
    {
        RequireBackingStore();
        var schema = $"col_conv_{Guid.CreateVersion7():n}"[..24];

        try
        {
            await using var host = await Boot(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Data:Sources:Default:Layout"] = nameof(StorageLayout.Columns),
                ["Koan:Data:Sources:Default:StorageLifecycle"] = "External",
                ["Koan:Data:Sources:Default:SearchPath"] = schema
            });

            var widgetTable = host.Services.GetRequiredService<DataProviderCatalog>().Find("postgres")!
                .ResolveStorage(typeof(ConvergenceWidget), null, host.Services);
            var probeTable = host.Services.GetRequiredService<DataProviderCatalog>().Find("postgres")!
                .ResolveStorage(typeof(HasContainsProbe), null, host.Services);

            await using (var conn = new NpgsqlConnection(Fixture.ConnectionString))
            {
                await conn.OpenAsync(TestContext.Current.CancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"""
                    DROP SCHEMA IF EXISTS "{schema}" CASCADE;
                    CREATE SCHEMA "{schema}";
                    CREATE TABLE "{schema}"."{widgetTable}" (
                        "id" text PRIMARY KEY,
                        "name" text NOT NULL,
                        "level" integer NOT NULL,
                        "score" integer NULL,
                        "tier" integer NOT NULL,
                        "tags" jsonb NOT NULL
                    );
                    CREATE TABLE "{schema}"."{probeTable}" (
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
                WHERE table_schema = @schema AND table_name = @table AND column_name = 'Json'
                """;
            check.Parameters.AddWithValue("schema", schema);
            check.Parameters.AddWithValue("table", widgetTable);
            Convert.ToInt64(await check.ExecuteScalarAsync(TestContext.Current.CancellationToken))
                .Should().Be(0L, "Columns layout must never add a Json document column");
        }
        finally
        {
            await using var conn = new NpgsqlConnection(Fixture.ConnectionString);
            await conn.OpenAsync(CancellationToken.None);
            await using var drop = conn.CreateCommand();
            drop.CommandText = $"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE";
            await drop.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
