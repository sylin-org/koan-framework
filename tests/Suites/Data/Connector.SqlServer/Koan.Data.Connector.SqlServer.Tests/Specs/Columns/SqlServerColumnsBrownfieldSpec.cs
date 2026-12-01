using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Relational.Orchestration;
using Microsoft.Data.SqlClient;

namespace Koan.Data.Connector.SqlServer.Tests.Specs.Columns;

/// <summary>
/// SQL Server Columns brownfield contract (DATA-0183): <c>IDENTITY(1,1)</c> insert/update/W2 path,
/// <c>rowversion</c> read-only column (<c>IsGenerated = true</c>), legacy <c>datetime</c> (risk R5), and
/// ruling Q3 refusal when binding <c>DateTimeOffset</c> to a naive <c>datetime</c>.
/// </summary>
public sealed class SqlServerColumnsBrownfieldSpec(SqlServerFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<SqlServerFixture>(fixture, output)
{
    private const string TableName = "sqlserver_brownfield_orders";

    [Fact(DisplayName = "SQL Server Columns: IDENTITY update path, rowversion read-only, legacy datetime, and Q3 refusal")]
    public async Task Identity_rowversion_and_legacy_datetime_work_and_naive_dto_refuses()
    {
        RequireBackingStore();

        await using (var conn = new SqlConnection(Fixture.ConnectionString))
        {
            await conn.OpenAsync(TestContext.Current.CancellationToken);
            await using var cmd = new SqlCommand($"""
                DROP TABLE IF EXISTS [dbo].[{TableName}];
                CREATE TABLE [dbo].[{TableName}] (
                    [id] bigint IDENTITY(1,1) PRIMARY KEY,
                    [display_name] nvarchar(200) NOT NULL,
                    [legacy_dt] datetime NOT NULL,
                    [row_ver] rowversion NOT NULL,
                    [amount] decimal(18, 2) NOT NULL,
                    [tags] nvarchar(max) NOT NULL
                );
                INSERT INTO [dbo].[{TableName}] ([display_name], [legacy_dt], [amount], [tags])
                VALUES (N'Ada Lovelace', '2026-03-01 10:00:00', 123.45, N'["vip"]');
                """, conn);
            await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var host = await BootAsync(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Data:Sources:SsCols:Adapter"] = "sqlserver",
            ["Koan:Data:Sources:SsCols:ConnectionString"] = Fixture.ConnectionString,
            ["Koan:Data:Sources:SsCols:StorageLifecycle"] = StorageLifecycle.External.ToString(),
            ["Koan:Data:Sources:SsCols:Access"] = DataSourceAccess.ReadWrite.ToString()
        });

        using (EntityContext.Source("SsCols"))
        {
            var report = await SqlServerOrder.Schema.Investigate();
            report.Paradigm.Should().Be(SchemaParadigm.RelationalFlatColumns);
            report.Properties.Single(p => p.Property == nameof(SqlServerOrder.RowVer))
                .State.Should().Be(SchemaBindingState.ReadOnly);

            // IDENTITY insert & update in place
            var loaded = (await SqlServerOrder.Get(1L))!;
            loaded.DisplayName.Should().Be("Ada Lovelace");
            loaded.LegacyDt.Should().Be(new DateTime(2026, 3, 1, 10, 0, 0));
            var initialVersion = loaded.RowVer;
            initialVersion.Should().NotBeEmpty();

            loaded.DisplayName = "Ada King";
            await loaded.Save();
            var updated = (await SqlServerOrder.Get(1L))!;
            updated.DisplayName.Should().Be("Ada King");
            updated.RowVer.Should().NotEqual(initialVersion);

            var created = await new SqlServerOrder
            {
                DisplayName = "Grace Hopper",
                LegacyDt = new DateTime(2026, 3, 2, 12, 0, 0),
                Amount = 50.00m,
                Tags = ["compiler"]
            }.Save();
            created.Id.Should().BeGreaterThan(1L);

            // Absent explicit Id -> W2
            await FluentActions.Invoking(() => new SqlServerOrder
            {
                Id = 999_999L,
                DisplayName = "Ghost",
                LegacyDt = DateTime.UtcNow
            }.Save())
                .Should().ThrowAsync<NotSupportedException>()
                .WithMessage($"{SchemaInvestigationCodes.GeneratedKeyAbsent}:*");

            // Ruling Q3: DateTimeOffset on naive datetime -> naive-timestamp-zone-required
            var q3 = (await FluentActions.Invoking(() => NaiveDtoOrder.All())
                .Should().ThrowAsync<SchemaMismatchException>()).Which;
            q3.Findings.Should().Contain(f => f.Code == SchemaInvestigationCodes.NaiveTimestampZoneRequired);
        }
    }

    [Storage(Name = TableName, Layout = StorageLayout.Columns)]
    private sealed class SqlServerOrder : Entity<long>
    {
        public string DisplayName { get; set; } = "";
        public DateTime LegacyDt { get; set; }
        public byte[] RowVer { get; set; } = [];
        public decimal Amount { get; set; }
        public List<string> Tags { get; set; } = [];
    }

    [Storage(Name = TableName, Layout = StorageLayout.Columns)]
    private sealed class NaiveDtoOrder : Entity<long>
    {
        public DateTimeOffset LegacyDt { get; set; }
    }
}
