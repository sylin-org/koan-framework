using System.ComponentModel.DataAnnotations.Schema;
using Koan.Data.Abstractions.Annotations;
using MySqlConnector;

namespace Koan.Data.Connector.MySql.Tests.Specs.Columns;

/// <summary>
/// Ruling Q1 (DATA-0183): on the Document layout, a <c>[Column("cust_nm")]</c> names the stored generated column
/// MySQL projects out of <c>Json</c>, while <c>ProjectedFrom</c> still reads <c>$.CustomerName</c>; an undeclared
/// property keeps its CLR name.
/// </summary>
public sealed class MySqlProjectedColumnNameSpec(MySqlFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<MySqlFixture>(fixture, output)
{
    private const string TableName = "KOAN_MYSQL_Q1_PROJ";

    [Fact(DisplayName = "MySQL Q1: projected generated column takes [Column] name while reads keep CLR JSON path")]
    public async Task Projected_generated_column_takes_Column_attribute_name()
    {
        RequireBackingStore();

        await using (var conn = new MySqlConnection(Fixture.ConnectionString))
        {
            await conn.OpenAsync(TestContext.Current.CancellationToken);
            await using var drop = conn.CreateCommand();
            drop.CommandText = $"DROP TABLE IF EXISTS `{TableName}`";
            await drop.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var host = await BootAsync();
        await new Q1ProjectedProbe { Id = "q1", CustomerName = "Ada", Rank = 7 }.Save();

        (await Q1ProjectedProbe.Where(x => x.CustomerName == "Ada")).Should().ContainSingle();

        await using var verify = new MySqlConnection(Fixture.ConnectionString);
        await verify.OpenAsync(TestContext.Current.CancellationToken);

        await using (var cols = verify.CreateCommand())
        {
            cols.CommandText = """
                SELECT column_name
                  FROM information_schema.columns
                 WHERE table_schema = DATABASE()
                   AND table_name = @table
                   AND extra LIKE '%GENERATED%'
                 ORDER BY ordinal_position
                """;
            cols.Parameters.AddWithValue("table", TableName);
            var generated = new List<string>();
            await using var reader = await cols.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
                generated.Add(reader.GetString(0));

            generated.Should().BeEquivalentTo(["cust_nm", nameof(Q1ProjectedProbe.Rank)]);
        }

        await using (var idx = verify.CreateCommand())
        {
            idx.CommandText = """
                SELECT column_name
                  FROM information_schema.statistics
                 WHERE table_schema = DATABASE()
                   AND table_name = @table
                   AND index_name = 'ix_mysql_q1_cust'
                """;
            idx.Parameters.AddWithValue("table", TableName);
            (await idx.ExecuteScalarAsync(TestContext.Current.CancellationToken)).Should().Be("cust_nm");
        }
    }

    [Storage(Name = TableName)]
    private sealed class Q1ProjectedProbe : Entity
    {
        [Index(Name = "ix_mysql_q1_cust")]
        [Column("cust_nm")]
        public string CustomerName { get; set; } = "";

        [Index(Name = "ix_mysql_q1_rank")]
        public int Rank { get; set; }
    }
}
