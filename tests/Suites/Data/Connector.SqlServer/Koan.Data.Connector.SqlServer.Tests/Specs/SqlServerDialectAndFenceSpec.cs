using Koan.Data.Abstractions.Analytics;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.SqlServer.Runtime;
using Koan.Data.Relational;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Connector.SqlServer.Tests.Specs;

/// <summary>
/// Dockerless unit proofs for SQL Server's shared RelationalStore/SqlServerProvider composition, WEB-0074 read-only
/// batch fence, capabilities surface, and NativeAOT runtime type name invariant.
/// </summary>
public sealed class SqlServerDialectAndFenceSpec
{
    [Fact(DisplayName = "SqlServerProvider and RelationalStore preserve NativeAOT names and implement unified relational contracts")]
    public void Provider_and_store_preserve_aot_names_and_relational_interfaces()
    {
        var providerType = typeof(SqlServerProvider);
        providerType.Name.Should().Be("SqlServerProvider");
        typeof(IDataStoreFactory).IsAssignableFrom(providerType).Should().BeTrue();
        typeof(IDataSourceNodeFactory).IsAssignableFrom(providerType).Should().BeTrue();
        typeof(IRelationalDialect).IsAssignableFrom(providerType).Should().BeTrue();
        typeof(IRelationalHoldLock).IsAssignableFrom(providerType).Should().BeTrue();
        typeof(IRelationalSavepoints).IsAssignableFrom(providerType).Should().BeTrue();
        typeof(IRelationalSetParameter).IsAssignableFrom(providerType).Should().BeTrue();
        typeof(IRelationalJsonPaths).IsAssignableFrom(providerType).Should().BeTrue();
        typeof(IRelationalFastCount).IsAssignableFrom(providerType).Should().BeTrue();
        typeof(IRelationalFastClear).IsAssignableFrom(providerType).Should().BeTrue();
        typeof(IRelationalDatabaseCreation).IsAssignableFrom(providerType).Should().BeTrue();
        typeof(IRelationalDdl).IsAssignableFrom(providerType).Should().BeTrue();

        var storeType = typeof(RelationalStore<Probe, string>);
        storeType.Name.Should().Be("RelationalStore`2");
        typeof(IDataStore<Probe, string>).IsAssignableFrom(storeType).Should().BeTrue();
        typeof(IConditionalRemove<string>).IsAssignableFrom(storeType).Should().BeTrue();
        typeof(IInsertOnly<Probe, string>).IsAssignableFrom(storeType).Should().BeTrue();
        typeof(IBoundedStoreQuery<Probe, string>).IsAssignableFrom(storeType).Should().BeTrue();
        typeof(IStoreAnalyticsComposer<Probe>).IsAssignableFrom(storeType).Should().BeTrue();
    }

    [Fact(DisplayName = "SqlServerProvider advertises ConditionalDelete, InsertOnly, AtomicCommit, and HeldTransaction")]
    public void Features_advertise_write_and_transaction_capabilities()
    {
        var claims = Koan.Data.Abstractions.DataClaimSet.For("sqlserver", new SqlServerProvider().DescribeClaims);

        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteConditionalDelete);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteInsertOnly);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteAtomicCommit);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteHeldTransaction);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteConditionalReplace);
        claims.Capabilities.Should().Contain(DataCapabilityIds.QueryFastCount);
    }

    [Fact(DisplayName = "SqlServerProvider emits expected T-SQL clauses and savepoints")]
    public void Dialect_emits_tsql_clauses_and_savepoints()
    {
        var provider = new SqlServerProvider();

        provider.CountExpression().Should().Be("COUNT_BIG(1)");
        provider.FastClearSql("[dbo].[Probe]").Should().Be("TRUNCATE TABLE [dbo].[Probe]");
        provider.LimitOne("SELECT [Id], [Json] FROM [dbo].[Probe] WHERE ([Id] = @key_0)")
            .Should().Be("SELECT TOP (1) [Id], [Json] FROM [dbo].[Probe] WHERE ([Id] = @key_0)");
        provider.PageClause(offset: 20, pageSize: 10).Should().Be("OFFSET 20 ROWS FETCH NEXT 10 ROWS ONLY");
        provider.FormatOrderTerm("[Age]", descending: false).Should().Be("[Age] ASC");
        provider.FormatOrderTerm("[Age]", descending: true).Should().Be("[Age] DESC");
        provider.Save("koan_raw_ro").Should().Be("SAVE TRANSACTION koan_raw_ro");
        provider.RollbackTo("koan_raw_ro").Should().Be("ROLLBACK TRANSACTION koan_raw_ro");
        provider.Release("koan_raw_ro").Should().BeNull();
        provider.Bind(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), typeof(DateTime))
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
        var act = () => RawSql.RequireReadOnlyBatchFence(sql, isPredicateFragment);
        act.Should().Throw<NotSupportedException>();
    }

    [Theory(DisplayName = "WEB-0074: ValidateRawRead permits valid single-statement predicates and SELECT queries")]
    [InlineData("[Value] > 15 AND [Name] <> 'delete'", true)]
    [InlineData("SELECT [Id], [Json] FROM [dbo].[Probe] WHERE [DeleteFlag] = 0", false)]
    public void ValidateRawRead_allows_safe_reads(string sql, bool isPredicateFragment)
    {
        var act = () => RawSql.RequireReadOnlyBatchFence(sql, isPredicateFragment);
        act.Should().NotThrow();
    }

    private sealed class Probe : IEntity<string>
    {
        public string Id { get; set; } = "";
    }
}
