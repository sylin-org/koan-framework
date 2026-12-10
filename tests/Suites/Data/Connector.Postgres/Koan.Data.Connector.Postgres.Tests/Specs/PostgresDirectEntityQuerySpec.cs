using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Relational.TestKit;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.Postgres.Tests.Specs;

/// <summary>
/// DATA-0162 on PostgreSQL: the shared bounded-read specs in this dialect, and the one claim that is written in it: a bounded
/// Direct read that writes is never cancelled, so its INSERT completes.
/// </summary>
public sealed class PostgresDirectEntityQuerySpec(PostgresFixture fixture, ITestOutputHelper output)
    : RelationalDirectBoundedReadSpecs<PostgresFixture>(fixture, output)
{
    protected override string FailsPastFiveRows
        => "SELECT CASE WHEN x > 5 THEN 1 / (x - x) ELSE x END AS v FROM generate_series(1, 1000000) AS g(x)";

    protected override string ThreeBillionRows
        => "SELECT a.x AS v FROM generate_series(1, 60000) AS a(x) CROSS JOIN generate_series(1, 50000) AS b(y)";

    [Fact(DisplayName = "Postgres: a bounded Direct read that writes is never cancelled: a SELECT then an INSERT under a Write effect runs the INSERT")]
    public async Task A_bounded_write_completes()
    {
        RequireBackingStore();
        await Execute("DROP TABLE IF EXISTS k14_marks; CREATE TABLE k14_marks (id int);");
        await using var host = await Boot();
        var data = host.Services.GetRequiredService<IDataService>();

        var rows = await data
            .Direct(source: $"entity:{typeof(DirectBoundProbe).FullName}")
            .Effect(DataOperationEffect.Write)
            .WithMaxRows(3)
            .Query("SELECT g FROM generate_series(1, 2000000) AS g; INSERT INTO k14_marks VALUES (1)");

        rows.Should().HaveCount(3);
        rows.Completion.Should().Be(RecordSetCompletion.RecordLimit);
        Convert.ToInt64(await Scalar("SELECT COUNT(*) FROM k14_marks")).Should().Be(1L, "the write the bounded read carried completed");
    }

    private async Task Execute(string sql)
    {
        await using var connection = new Npgsql.NpgsqlConnection(Fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 120;
        await command.ExecuteNonQueryAsync();
    }

    private async Task<object?> Scalar(string sql)
    {
        await using var connection = new Npgsql.NpgsqlConnection(Fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }
}
