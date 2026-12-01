using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Sources;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Data.Relational.Orchestration;
using MySqlConnector;

namespace Koan.Data.Connector.MySql.Tests.Specs.Columns;

/// <summary>
/// MySQL Columns brownfield contract (DATA-0183): <c>tinyint(1)</c> boolean family, CI collation matching,
/// <c>AUTO_INCREMENT</c> key, <c>GENERATED ALWAYS AS ... STORED</c> computed column, <c>json</c> collection,
/// and projection-over-value protection against a real column.
/// </summary>
public sealed class MySqlColumnsBrownfieldSpec(MySqlFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<MySqlFixture>(fixture, output)
{
    private const string TableName = "mysql_brownfield_accounts";
    private const string ProjectionGuardTable = "mysql_projection_value_guard";

    [Fact(DisplayName = "MySQL Columns: tinyint(1), CI collation, AUTO_INCREMENT, generated column, and json")]
    public async Task Tinyint_boolean_ci_collation_autoincrement_and_generated_column_work()
    {
        RequireBackingStore();

        await using (var conn = new MySqlConnection(Fixture.ConnectionString))
        {
            await conn.OpenAsync(TestContext.Current.CancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                DROP TABLE IF EXISTS `{TableName}`;
                CREATE TABLE `{TableName}` (
                    `id` bigint AUTO_INCREMENT PRIMARY KEY,
                    `display_name` varchar(200) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci NOT NULL,
                    `is_active` tinyint(1) NOT NULL,
                    `amount` decimal(18, 2) NOT NULL,
                    `computed_upper` varchar(200) GENERATED ALWAYS AS (UPPER(`display_name`)) STORED,
                    `tags` json NOT NULL
                ) ENGINE=InnoDB;
                INSERT INTO `{TableName}` (`display_name`, `is_active`, `amount`, `tags`)
                VALUES ('Ada Lovelace', 1, 123.45, '["vip","mysql"]');
                """;
            await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var host = await BootAsync(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Data:Sources:MySqlCols:Adapter"] = "mysql",
            ["Koan:Data:Sources:MySqlCols:ConnectionString"] = Fixture.ConnectionString,
            ["Koan:Data:Sources:MySqlCols:StorageLifecycle"] = StorageLifecycle.External.ToString(),
            ["Koan:Data:Sources:MySqlCols:Access"] = DataSourceAccess.ReadWrite.ToString()
        });

        using (EntityContext.Source("MySqlCols"))
        {
            var report = await MySqlAccount.Schema.Investigate();
            report.Paradigm.Should().Be(SchemaParadigm.RelationalFlatColumns);
            report.Properties.Single(p => p.Property == nameof(MySqlAccount.ComputedUpper))
                .State.Should().Be(SchemaBindingState.ReadOnly);

            var loaded = (await MySqlAccount.Get(1L))!;
            loaded.IsActive.Should().BeTrue();
            loaded.Amount.Should().Be(123.45m);
            loaded.ComputedUpper.Should().Be("ADA LOVELACE");
            loaded.Tags.Should().Equal("vip", "mysql");

            var created = await new MySqlAccount
            {
                DisplayName = "Grace Hopper",
                IsActive = false,
                Amount = 50.00m,
                ComputedUpper = "IGNORED",
                Tags = ["compiler"]
            }.Save();
            created.Id.Should().BeGreaterThan(1L);
            (await MySqlAccount.Get(created.Id))!.ComputedUpper.Should().Be("GRACE HOPPER");

            await PushdownGuard.NothingFallsBack(host.Services, "MySQL Columns pushdown", async () =>
            {
                (await MySqlAccount.Where(a => a.DisplayName == "ada lovelace")).Should().ContainSingle(
                    "MySQL CI collation compares case-insensitively");
                (await MySqlAccount.Where(a => a.IsActive)).Should().ContainSingle();
                (await MySqlAccount.Where(a => a.Tags.Contains("vip"))).Should().ContainSingle();
            });
        }
    }

    [Fact(DisplayName = "MySQL: projection over a real non-generated value column refuses without replacing it")]
    public async Task Projection_over_value_column_refuses_without_replacing_it()
    {
        RequireBackingStore();

        await using (var conn = new MySqlConnection(Fixture.ConnectionString))
        {
            await conn.OpenAsync(TestContext.Current.CancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                DROP TABLE IF EXISTS `{ProjectionGuardTable}`;
                CREATE TABLE `{ProjectionGuardTable}` (
                    `Id` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL PRIMARY KEY,
                    `Json` json NOT NULL,
                    `Rank` int NULL
                ) ENGINE=InnoDB;
                INSERT INTO `{ProjectionGuardTable}` (`Id`, `Json`, `Rank`) VALUES ('p1', '{"Rank":1}', 99);
                """;
            await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var host = await BootAsync();

        var thrown = (await FluentActions.Invoking(() => ProjectionValueGuardProbe.Get("p1"))
            .Should().ThrowAsync<SchemaMismatchException>()).Which;
        thrown.Findings.Should().Contain(f => f.Code == SchemaInvestigationCodes.ProjectionOverValue)
            .Which.Subject.Should().Be(nameof(ProjectionValueGuardProbe.Rank));

        await using var verify = new MySqlConnection(Fixture.ConnectionString);
        await verify.OpenAsync(TestContext.Current.CancellationToken);
        await using var check = verify.CreateCommand();
        check.CommandText = $"SELECT `Rank` FROM `{ProjectionGuardTable}` WHERE `Id` = 'p1'";
        Convert.ToInt32(await check.ExecuteScalarAsync(TestContext.Current.CancellationToken))
            .Should().Be(99, "Koan must never replace or drop a real column holding its own values");
    }

    [Storage(Name = TableName, Layout = StorageLayout.Columns)]
    private sealed class MySqlAccount : Entity<long>
    {
        public string DisplayName { get; set; } = "";
        public bool IsActive { get; set; }
        public decimal Amount { get; set; }
        public string ComputedUpper { get; set; } = "";
        public List<string> Tags { get; set; } = [];
    }

    [Storage(Name = ProjectionGuardTable)]
    private sealed class ProjectionValueGuardProbe : Entity
    {
        [Index(Name = "ix_mysql_guard_rank")]
        public int Rank { get; set; }
    }
}
