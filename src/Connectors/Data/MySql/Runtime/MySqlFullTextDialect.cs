using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Relational;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Connector.MySql.Runtime;

internal sealed class MySqlFullTextDialect : IRelationalFullTextDialect
{
    internal static MySqlFullTextDialect Instance { get; } = new();

    private MySqlFullTextDialect() { }

    public bool HasNativeSnippet => false;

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
        var column = MySqlDialect.Quote(MySqlLexical.ColumnName);
        var select = $"SELECT {plan.Select}, MATCH ({column}) AGAINST (@koan_match IN BOOLEAN MODE) AS koan_score";
        if (query.Snippet is not null)
            select += ", NULL AS koan_snippet";
        parameters.Add("koan_match", MySqlLexical.Match(query));
        return $"{select} FROM {plan.QualifiedTable} " +
               $"WHERE MATCH ({column}) AGAINST (@koan_match IN BOOLEAN MODE)" +
               (whereSql is null ? string.Empty : $" AND ({whereSql})") +
               $" ORDER BY koan_score DESC, {string.Join(", ", plan.IdentityRoots.Select(MySqlDialect.Quote))}" +
               $" LIMIT {query.Limit} OFFSET {query.Offset}";
    }

    public string? BuildRebuildSql<TEntity, TKey>(
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalLexicalDefinition lexical)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull => null;

    public string? BuildIndexedCountSql<TEntity, TKey>(
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalLexicalDefinition lexical)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull => null;

    public bool ShouldRetry(Exception exception, int attempt) => false;

    public string FormatMissingIndexError(
        Type entityType,
        string source,
        string provider,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical) =>
        $"{entityType.Name} declares [Searchable] properties, but route '{source}' on provider " +
        $"'{provider}' does not hold its lexical index '{lexical.Name}' (the generated column " +
        $"'{MySqlLexical.ColumnName}' and the FULLTEXT index '{MySqlLexical.IndexName(table)}'). Allow DDL on the route " +
        $"({Infrastructure.Constants.Configuration.Section}:DdlPolicy=AutoCreate) so the next use creates them, or create " +
        "the column and the index yourself.";
}
