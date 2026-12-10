using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Relational.TestKit;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.SqlServer.Tests.Specs;

/// <summary>
/// DATA-0162 on SQL Server: the shared bounded-read specs in this dialect, and the one claim that is written in it: a bounded
/// Direct read that writes is never cancelled, so its UPDATE ... OUTPUT over 100 rows (bound 3) updates every row.
/// </summary>
public sealed class SqlServerDirectEntityQuerySpec(SqlServerFixture fixture, ITestOutputHelper output)
    : RelationalDirectBoundedReadSpecs<SqlServerFixture>(fixture, output)
{
    protected override string FailsPastFiveRows
        => "SELECT CASE WHEN n > 5 THEN 1 / (n - n) ELSE n END AS v FROM (SELECT TOP 1000000 ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n FROM sys.all_columns AS a CROSS JOIN sys.all_columns AS b) AS t";

    protected override string ThreeBillionRows
        => "SELECT TOP 3000000000 a.object_id AS v FROM sys.all_columns AS a CROSS JOIN sys.all_columns AS b CROSS JOIN sys.all_columns AS c";

    [Fact(DisplayName = "SqlServer: a bounded Direct read that writes is never cancelled: an UPDATE ... OUTPUT over 100 rows (bound 3) updates every row")]
    public async Task A_bounded_write_completes()
    {
        RequireBackingStore();
        await Execute("IF OBJECT_ID(N'dbo.k14_writes') IS NOT NULL DROP TABLE dbo.k14_writes; CREATE TABLE dbo.k14_writes (id int PRIMARY KEY, touched bit NOT NULL); INSERT INTO dbo.k14_writes (id, touched) SELECT TOP 100 ROW_NUMBER() OVER (ORDER BY (SELECT NULL)), 0 FROM sys.all_columns AS a CROSS JOIN sys.all_columns AS b;");
        await using var host = await Boot();
        var data = host.Services.GetRequiredService<IDataService>();

        var rows = await data
            .Direct(source: $"entity:{typeof(DirectBoundProbe).FullName}")
            .Effect(DataOperationEffect.Write)
            .WithMaxRows(3)
            .Query("UPDATE dbo.k14_writes SET touched = 1 OUTPUT inserted.id");

        rows.Should().HaveCount(3);
        rows.Completion.Should().Be(RecordSetCompletion.RecordLimit);
        Convert.ToInt64(await Scalar("SELECT COUNT_BIG(*) FROM dbo.k14_writes WHERE touched = 1")).Should().Be(100L, "the write the bounded read carried completed");
    }

    private async Task Execute(string sql)
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(Fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 120;
        await command.ExecuteNonQueryAsync();
    }

    private async Task<object?> Scalar(string sql)
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(Fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }
}
