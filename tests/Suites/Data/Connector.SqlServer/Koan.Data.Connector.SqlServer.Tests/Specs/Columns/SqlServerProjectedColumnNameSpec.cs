using System.ComponentModel.DataAnnotations.Schema;
using Koan.Data.Abstractions.Annotations;
using Microsoft.Data.SqlClient;

namespace Koan.Data.Connector.SqlServer.Tests.Specs.Columns;

/// <summary>
/// Ruling Q1 (DATA-0183): on the Document layout, a <c>[Column("cust_nm")]</c> names the persisted computed column
/// SQL Server projects out of <c>Json</c>, while <c>ProjectedFrom</c> still reads <c>$.CustomerName</c>; an
/// undeclared property keeps its CLR name. A declared index lands on that named column where the store can key
/// the value; SQL Server declines free text as an index key (<c>SqlServerStoreFeatures.CanIndexKey</c>), so the
/// index is proved on the integer column and the text one is proved absent.
/// </summary>
public sealed class SqlServerProjectedColumnNameSpec(SqlServerFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<SqlServerFixture>(fixture, output)
{
    private const string TableName = "KOAN_SQLSERVER_Q1_PROJ";

    [Fact(DisplayName = "SQL Server Q1: projected computed column takes [Column] name while reads keep CLR JSON path")]
    public async Task Projected_computed_column_takes_Column_attribute_name()
    {
        RequireBackingStore();

        await using (var conn = new SqlConnection(Fixture.ConnectionString))
        {
            await conn.OpenAsync(TestContext.Current.CancellationToken);
            await using var drop = new SqlCommand($"DROP TABLE IF EXISTS [dbo].[{TableName}]", conn);
            await drop.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var host = await Boot();
        await new Q1ProjectedProbe { Id = "q1", CustomerName = "Ada", Rank = 7 }.Save();

        (await Q1ProjectedProbe.Where(x => x.CustomerName == "Ada")).Should().ContainSingle();

        await using var verify = new SqlConnection(Fixture.ConnectionString);
        await verify.OpenAsync(TestContext.Current.CancellationToken);

        await using (var cols = new SqlCommand("""
            SELECT c.name
              FROM sys.computed_columns AS c
             WHERE c.object_id = OBJECT_ID(@table)
             ORDER BY c.column_id
            """, verify))
        {
            cols.Parameters.AddWithValue("table", $"[dbo].[{TableName}]");
            var computed = new List<string>();
            await using var reader = await cols.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
                computed.Add(reader.GetString(0));

            computed.Should().BeEquivalentTo(["cust_nm", "rank_no", nameof(Q1ProjectedProbe.Score)]);
        }

        await using (var idx = new SqlCommand("""
            SELECT c.name
              FROM sys.indexes AS i
              JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
              JOIN sys.columns AS c ON c.object_id = i.object_id AND c.column_id = ic.column_id
             WHERE i.object_id = OBJECT_ID(@table) AND i.name = @index
            """, verify))
        {
            idx.Parameters.AddWithValue("table", $"[dbo].[{TableName}]");
            var index = idx.Parameters.Add("index", System.Data.SqlDbType.NVarChar, 128);

            index.Value = "ix_ss_q1_rank";
            (await idx.ExecuteScalarAsync(TestContext.Current.CancellationToken)).Should().Be("rank_no");
            index.Value = "ix_ss_q1_score";
            (await idx.ExecuteScalarAsync(TestContext.Current.CancellationToken)).Should().Be(nameof(Q1ProjectedProbe.Score));
            index.Value = "ix_ss_q1_cust";
            (await idx.ExecuteScalarAsync(TestContext.Current.CancellationToken)).Should().BeNull(
                "free text can exceed SQL Server's 1700-byte key limit, so the index is declined rather than built");
        }
    }

    [Storage(Name = TableName)]
    private sealed class Q1ProjectedProbe : Entity
    {
        [Index(Name = "ix_ss_q1_cust")]
        [Column("cust_nm")]
        public string CustomerName { get; set; } = "";

        [Index(Name = "ix_ss_q1_rank")]
        [Column("rank_no")]
        public int Rank { get; set; }

        [Index(Name = "ix_ss_q1_score")]
        public int Score { get; set; }
    }
}
