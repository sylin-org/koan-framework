using Koan.Data.AdapterSurface.TestKit;
using Npgsql;

namespace Koan.Data.Connector.Postgres.Tests.Specs.Filtering;

/// <summary>
/// Postgres derivation of the shared filter-convergence oracle (<see cref="FilterConvergence"/>,
/// ARCH-0079). Container-backed (ARCH-0091): skips when Docker is unavailable, otherwise runs every
/// filter through the real Postgres adapter and the in-memory floor and asserts identical id-sets.
/// </summary>
public sealed class PostgresFilterConvergenceSpec(PostgresFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<PostgresFixture>(fixture, output)
{
    [Fact(DisplayName = "Postgres: every filter converges with the in-memory oracle")]
    public async Task Adapter_converges_with_oracle_across_the_corpus()
    {
        RequireBackingStore();
        var schema = $"doc_conv_{Guid.CreateVersion7():n}"[..24];
        try
        {
            await using var host = await Boot(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Data:Sources:Default:SearchPath"] = schema
            });
            await FilterConvergence.AssertPushesDown(host.Services);
        }
        finally
        {
            await DropSchema(schema);
        }
    }

    [Fact(DisplayName = "Postgres: every dictionary key addresses its own member on the store")]
    public async Task Dictionary_keys_converge_with_oracle_and_never_reach_the_parser_as_sql()
    {
        RequireBackingStore();
        var schema = $"dict_conv_{Guid.CreateVersion7():n}"[..24];
        try
        {
            await using var host = await Boot(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Data:Sources:Default:SearchPath"] = schema
            });
            await DictionaryKeyConvergence.AssertPushesDown(host.Services);
        }
        finally
        {
            await DropSchema(schema);
        }
    }

    private async Task DropSchema(string schema)
    {
        await using var conn = new NpgsqlConnection(Fixture.ConnectionString);
        await conn.OpenAsync(CancellationToken.None);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE";
        await cmd.ExecuteNonQueryAsync(CancellationToken.None);
    }
}
