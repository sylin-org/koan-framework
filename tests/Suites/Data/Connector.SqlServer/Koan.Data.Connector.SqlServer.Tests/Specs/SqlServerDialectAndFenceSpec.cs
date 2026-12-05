using Koan.Core.Capabilities;
using Koan.Data.Abstractions.Analytics;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Connector.SqlServer.Runtime;
using Koan.Data.Relational.Execution;

namespace Koan.Data.Connector.SqlServer.Tests.Specs;

/// <summary>
/// Dockerless unit proofs for SQL Server's collapsed repository dialect, WEB-0074 read-only batch fence,
/// capabilities surface, and NativeAOT runtime type name invariant.
/// </summary>
public sealed class SqlServerDialectAndFenceSpec
{
    [Fact(DisplayName = "SqlServerRepository preserves exact NativeAOT type name and implements unified relational facets")]
    public void Repository_preserves_aot_name_and_relational_interfaces()
    {
        var repoType = typeof(SqlServerRepository<Probe, string>);
        repoType.Name.Should().Be("SqlServerRepository`2");
        typeof(RelationalRepositoryBase<Probe, string>).IsAssignableFrom(repoType).Should().BeTrue();
        typeof(IConditionalDeleteRepository<Probe, string>).IsAssignableFrom(repoType).Should().BeTrue();
        typeof(IInsertOnlyRepository<Probe, string>).IsAssignableFrom(repoType).Should().BeTrue();
        typeof(IBoundedQueryRepository<Probe, string>).IsAssignableFrom(repoType).Should().BeTrue();
        typeof(IAnalyticsQueryComposer<Probe>).IsAssignableFrom(repoType).Should().BeTrue();
    }

    [Fact(DisplayName = "SqlServerFeatures advertises ConditionalDelete, InsertOnly, AtomicCommit, and HeldTransaction")]
    public void Features_advertise_write_and_transaction_capabilities()
    {
        var claims = Koan.Data.Abstractions.DataClaimSet.For("sqlserver", SqlServerFeatures.Declare);

        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteConditionalDelete);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteInsertOnly);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteAtomicCommit);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteHeldTransaction);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteConditionalReplace);
        claims.Capabilities.Should().Contain(DataCapabilityIds.QueryFastCount);
    }

    [Fact(DisplayName = "SqlServerRepositoryDialect emits expected T-SQL clauses and savepoints")]
    public void Dialect_emits_tsql_clauses_and_savepoints()
    {
        IRelationalRepositoryDialect dialect = SqlServerRepositoryDialect.Instance;

        dialect.CountExpression.Should().Be("COUNT_BIG(1)");
        dialect.FastClearVerb.Should().Be("TRUNCATE TABLE");
        dialect.LimitOne("SELECT [Id], [Json] FROM [dbo].[Probe] WHERE ([Id] = @key_0)")
            .Should().Be("SELECT TOP (1) [Id], [Json] FROM [dbo].[Probe] WHERE ([Id] = @key_0)");
        dialect.PageClause(offset: 20, pageSize: 10).Should().Be("OFFSET 20 ROWS FETCH NEXT 10 ROWS ONLY");
        dialect.FormatOrderTerm("[Age]", desc: false).Should().Be("[Age] ASC");
        dialect.FormatOrderTerm("[Age]", desc: true).Should().Be("[Age] DESC");
        dialect.SavepointSql("koan_raw_ro").Should().Be("SAVE TRANSACTION koan_raw_ro");
        dialect.RollbackSavepointSql("koan_raw_ro").Should().Be("ROLLBACK TRANSACTION koan_raw_ro");
        dialect.ReleaseSavepointSql("koan_raw_ro").Should().BeNull();
        dialect.NormalizeParameter!(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc))
            .Should().BeOfType<SqlServerDateTime>();
    }

    [Theory(DisplayName = "WEB-0074: ValidateRawRead rejects multi-statement batches, GO, mutating keywords, and unbalanced syntax")]
    [InlineData("1 = 1; DROP TABLE [dbo].[Probe]", true)]
    [InlineData("SELECT 1\nGO\nDELETE FROM [dbo].[Probe]", false)]
    [InlineData("1 = 1 DELETE FROM [dbo].[Probe]", true)]
    [InlineData("1 = 1) OR (1 = 1", true)]
    [InlineData("EXEC sp_executesql N'SELECT 1'", false)]
    [InlineData("[Name] = 'unclosed", true)]
    public void ValidateRawRead_rejects_unsafe_batches_and_mutations(string sql, bool isPredicateFragment)
    {
        IRelationalRepositoryDialect dialect = SqlServerRepositoryDialect.Instance;

        var act = () => dialect.ValidateRawRead(sql, isPredicateFragment);
        act.Should().Throw<NotSupportedException>();
    }

    [Theory(DisplayName = "WEB-0074: ValidateRawRead permits valid single-statement predicates and SELECT queries")]
    [InlineData("[Value] > 15 AND [Name] <> 'delete'", true)]
    [InlineData("SELECT [Id], [Json] FROM [dbo].[Probe] WHERE [DeleteFlag] = 0", false)]
    public void ValidateRawRead_allows_safe_reads(string sql, bool isPredicateFragment)
    {
        IRelationalRepositoryDialect dialect = SqlServerRepositoryDialect.Instance;

        var act = () => dialect.ValidateRawRead(sql, isPredicateFragment);
        act.Should().NotThrow();
    }

    private sealed class Probe : IEntity<string>
    {
        public string Id { get; set; } = "";
    }
}
