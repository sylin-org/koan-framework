using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Relational;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Orchestration;
using Microsoft.Data.Sqlite;

namespace Koan.Data.Connector.Sqlite.Runtime;

internal sealed class SqliteFullTextDialect : IRelationalFullTextDialect
{
    internal static SqliteFullTextDialect Instance { get; } = new();

    private SqliteFullTextDialect() { }

    public bool HasNativeSnippet => true;

    public string BuildSearchSql<TEntity, TKey>(
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalLexicalDefinition lexical,
        LexicalQuery query,
        string? whereSql,
        SqlParameters parameters,
        IRelationalRepositoryDialect repositoryDialect)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var index = SqliteDialect.Quote(SqliteLexical.IndexName(plan.Table));
        // bm25 is lower-is-better; the score answered is its negation so that, as on every store, higher ranks first.
        // FTS5's auxiliary functions and MATCH name the virtual table itself, never an alias of it.
        var select = $"SELECT {plan.Select}, -bm25({index}) AS koan_score";
        if (query.Snippet is { } snippet)
        {
            select += $", snippet({index}, -1, @open, @close, @gap, @words) AS koan_snippet";
            parameters.Add("open", snippet.Open);
            parameters.Add("close", snippet.Close);
            parameters.Add("gap", "…");
            parameters.Add("words", snippet.Words);
        }
        parameters.Add("match", SqliteLexical.Match(query));
        return $"{select} FROM {index} JOIN {plan.QualifiedTable} AS koan_row ON koan_row.rowid = {index}.rowid " +
               $"WHERE {index} MATCH @match" + (whereSql is null ? string.Empty : $" AND ({whereSql})") +
               $" ORDER BY bm25({index}), {string.Join(", ", plan.IdentityRoots.Select(static root => $"koan_row.{SqliteDialect.Quote(root)}"))}" +
               $" LIMIT {query.Limit} OFFSET {query.Offset}";
    }

    public string BuildRebuildSql<TEntity, TKey>(
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalLexicalDefinition lexical)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var index = SqliteDialect.Quote(SqliteLexical.IndexName(plan.Table));
        return $"INSERT INTO {index}({index}) VALUES ('rebuild')";
    }

    public string BuildIndexedCountSql<TEntity, TKey>(
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalLexicalDefinition lexical)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull =>
        $"SELECT COUNT(1) FROM {SqliteDialect.Quote(SqliteLexical.DocumentSizeName(plan.Table))}";

    // SQLite FTS5 raises SQLITE_SCHEMA (17, "vtable constructor failed") if another connection bumps the schema
    // cookie while the virtual table initializes; re-preparing on a fresh session succeeds once settled.
    public bool ShouldRetry(Exception exception, int attempt) =>
        exception is SqliteException { SqliteErrorCode: 17 } && attempt < 2;

    public string FormatMissingIndexError(
        Type entityType,
        string source,
        string provider,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical) =>
        $"{entityType.Name} declares [Searchable] properties, but route '{source}' on provider " +
        $"'{provider}' does not hold its lexical index '{lexical.Name}' (the FTS5 table " +
        $"'{SqliteLexical.IndexName(table.Name)}', its source view and its triggers). Allow DDL on the route " +
        $"({Infrastructure.Constants.Configuration.Keys.DdlPolicy}=AutoCreate) so the next use creates it, or create " +
        "the structures yourself.";
}
