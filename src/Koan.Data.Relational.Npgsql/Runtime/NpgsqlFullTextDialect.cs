using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Relational.Npgsql.Runtime;

internal sealed class NpgsqlFullTextDialect : IRelationalFullTextDialect
{
    internal static NpgsqlFullTextDialect Instance { get; } = new();

    private NpgsqlFullTextDialect() { }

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
        var column = NpgsqlDialect.Quote(NpgsqlLexical.ColumnName);
        var configuration = NpgsqlLexical.Configuration(lexical);
        var select = $"SELECT {plan.Select}, ts_rank_cd({column}, koan_query)::float8 AS koan_score";
        if (query.Snippet is { } snippet)
        {
            select += $", ts_headline({configuration}, {NpgsqlLexical.Text(plan.Dialect, lexical)}, koan_query, @koan_headline) AS koan_snippet";
            parameters.Add("koan_headline", NpgsqlLexical.Headline(snippet));
        }
        parameters.Add("koan_match", NpgsqlLexical.Match(query));
        return $"{select} FROM {plan.QualifiedTable}, {NpgsqlLexical.QueryFunction(query)}({configuration}, @koan_match) AS koan_query " +
               $"WHERE {column} @@ koan_query" + (whereSql is null ? string.Empty : $" AND ({whereSql})") +
               $" ORDER BY koan_score DESC, {string.Join(", ", plan.IdentityRoots.Select(NpgsqlDialect.Quote))}" +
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
        $"'{NpgsqlLexical.ColumnName}' and the index '{NpgsqlLexical.IndexName(table)}'). Allow DDL on the route " +
        "(DdlPolicy=AutoCreate) so the next use creates them, or create the column and the index yourself.";
}
