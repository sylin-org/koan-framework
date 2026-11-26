using AwesomeAssertions;
using Koan.Data.Relational.Ado;
using Xunit;

namespace Koan.Data.Relational.Tests;

/// <summary>
/// WEB-0074: defense-in-depth batch fence for dialects such as T-SQL that execute multi-statement batches
/// without a semicolon or inside savepoints.
/// </summary>
public sealed class RawSqlReadOnlyFenceSpec
{
    [Theory]
    [InlineData("1 = 1")]
    [InlineData("\"Name\" = @name AND (\"Age\" > @min OR \"Active\" = 1)")]
    [InlineData("[Go] = 1 AND [Status] = 'DELETE DROP UPDATE'")]
    [InlineData("\"UPDATE\" = @update AND `INSERT` = $delete")]
    [InlineData("Name = 'it''s DROP TABLE' AND CreatedAt > @into")]
    [InlineData("/* DROP TABLE widgets */ 1 = 1 -- INSERT INTO foo")]
    [InlineData("koan_row.Status = 'ok' AND [dbo]]name] = @val")]
    public void Safe_predicates_pass_batch_fence(string sql)
        => RawSql.RequireReadOnlyBatchFence(sql, isPredicateFragment: true);

    [Theory]
    [InlineData("SELECT Id, Json FROM Doc WHERE Id = @id")]
    [InlineData("SELECT (1) AS One")]
    [InlineData("SELECT [Name] FROM [Widgets] WHERE [Status] = 'CREATE TABLE'")]
    public void Safe_full_select_statements_pass_batch_fence(string sql)
        => RawSql.RequireReadOnlyBatchFence(sql, isPredicateFragment: false);

    [Theory]
    [InlineData("1 = 1; DROP TABLE widgets")]
    [InlineData("1 = 1\0")]
    [InlineData("'unclosed string")]
    [InlineData("\"unclosed identifier")]
    [InlineData("[unclosed bracket")]
    [InlineData("`unclosed backtick")]
    [InlineData("1 = 1 /* unclosed block comment")]
    [InlineData("1 = 1) DROP TABLE widgets")]
    [InlineData("1 = 1) SELECT 1")]
    [InlineData("(1 = 1")]
    public void Unclosed_constructs_separators_or_unbalanced_parens_in_predicates_are_refused(string sql)
    {
        var act = () => RawSql.RequireReadOnlyBatchFence(sql, isPredicateFragment: true);

        act.Should().Throw<NotSupportedException>();
    }

    [Theory]
    [InlineData("SELECT 1\nGO")]
    [InlineData("SELECT 1\r\n  go  \r\nSELECT 2")]
    [InlineData("GO -- batch separator")]
    [InlineData("SELECT 1\nGO 5")]
    public void Standalone_GO_batch_separators_are_refused(string sql)
    {
        var act = () => RawSql.RequireReadOnlyBatchFence(sql, isPredicateFragment: false);

        act.Should().Throw<NotSupportedException>();
    }

    [Theory]
    [InlineData("INSERT")]
    [InlineData("update")]
    [InlineData("DELETE")]
    [InlineData("MERGE")]
    [InlineData("DROP")]
    [InlineData("CREATE")]
    [InlineData("ALTER")]
    [InlineData("TRUNCATE")]
    [InlineData("EXEC")]
    [InlineData("EXECUTE")]
    [InlineData("INTO")]
    [InlineData("BULK")]
    [InlineData("WRITETEXT")]
    [InlineData("UPDATETEXT")]
    [InlineData("DBCC")]
    [InlineData("GRANT")]
    [InlineData("REVOKE")]
    [InlineData("DENY")]
    [InlineData("BACKUP")]
    [InlineData("RESTORE")]
    [InlineData("RECONFIGURE")]
    [InlineData("SHUTDOWN")]
    [InlineData("KILL")]
    [InlineData("WAITFOR")]
    [InlineData("OPENROWSET")]
    [InlineData("OPENDATASOURCE")]
    [InlineData("ATTACH")]
    [InlineData("DETACH")]
    [InlineData("COPY")]
    [InlineData("CALL")]
    [InlineData("PRAGMA")]
    [InlineData("VACUUM")]
    public void Mutating_procedural_and_admin_keywords_are_refused(string keyword)
    {
        var act = () => RawSql.RequireReadOnlyBatchFence($"1 = 1 {keyword} something", isPredicateFragment: true);

        act.Should().Throw<NotSupportedException>();
    }
}
