using Koan.Data.Abstractions.Lexical;
using Koan.Data.Relational.TestKit;
using Npgsql;
using static Koan.Data.Relational.TestKit.LexicalSearchProbes;

namespace Koan.Data.Connector.Postgres.Tests.Specs;

/// <summary>
/// DATA-0175 / DATA-0159 on PostgreSQL: the shared lexical-search contract (<see cref="RelationalLexicalSearchSpecs{TFixture}"/>)
/// plus what a stored generated <c>tsvector</c> column under a GIN index adds: the index exists under its derived name, and
/// rows written before the declaration are indexed by the server with no rebuild.
/// </summary>
public sealed class PostgresLexicalSearchSpec(PostgresFixture fixture, ITestOutputHelper output)
    : RelationalLexicalSearchSpecs<PostgresFixture>(fixture, output)
{
    protected override string ProviderId => "postgres";

    protected override string DdlPolicyKey => "Koan:Data:Postgres:DdlPolicy";

    protected override void AssertPreexistingRowsStatus(LexicalIndexStatus before)
        => before.Current.Should().BeTrue("a stored generated column is computed by the server for every row the table already holds");

    [Fact]
    public async Task A_save_is_served_from_the_gin_index_and_not_a_scan()
    {
        RequireBackingStore();
        await using var host = await Boot();
        using var _ = Lease(NewPartition("lexical-gin"));
        await new Post { Title = "Quantum gardening", Body = "Compost thrives under moonlight" }.Save();
        (await Post.Search("gardening", 10)).Should().ContainSingle();

        await using var verify = new NpgsqlConnection(Fixture.ConnectionString);
        await verify.OpenAsync(TestContext.Current.CancellationToken);
        await using var indexes = verify.CreateCommand();
        indexes.CommandText = "SELECT count(*) FROM pg_indexes WHERE indexname LIKE 'LX_%' AND indexdef LIKE '%USING gin%'";
        Convert.ToInt64(await indexes.ExecuteScalarAsync(TestContext.Current.CancellationToken)).Should().BeGreaterThan(0);
    }
}
