using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Relational.Execution;

/// <summary>Table identity and column selection summary handed to <see cref="IRelationalFullText"/> builders.</summary>
public sealed record RelationalFullTextTarget(
    string Table,
    string QualifiedTable,
    string SelectQualified,
    IReadOnlyList<string> IdentityRoots);

/// <summary>
/// Native full-text search, index rebuild, indexed-row counting, transient retry, and missing-index
/// diagnostics implemented by relational providers that support <c>DataCapabilityIds.QueryLexical</c> (Rel §4).
/// </summary>
public interface IRelationalFullText
{
    /// <summary>
    /// Whether <see cref="BuildSearchSql{TEntity, TKey}"/> populates <c>koan_snippet</c> natively when
    /// <see cref="LexicalQuery.Snippet"/> is requested.
    /// </summary>
    bool HasNativeSnippet { get; }

    /// <summary>Builds the ranked lexical search query, appending dialect-specific lexical parameters.</summary>
    string BuildSearchSql<TEntity, TKey>(
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalLexicalDefinition lexical,
        LexicalQuery query,
        string? whereSql,
        SqlParameters parameters,
        IRelationalDialect dialect)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull =>
        BuildSearchSql(
            new RelationalFullTextTarget(
                plan.Table,
                plan.QualifiedTable,
                plan.SelectQualified(plan.QualifiedTable),
                plan.IdentityRoots),
            lexical,
            query,
            whereSql,
            parameters,
            dialect);

    /// <summary>Builds the ranked lexical search query against a <see cref="RelationalFullTextTarget"/>.</summary>
    string BuildSearchSql(
        RelationalFullTextTarget target,
        RelationalLexicalDefinition lexical,
        LexicalQuery query,
        string? whereSql,
        SqlParameters parameters,
        IRelationalDialect dialect) =>
        throw new NotSupportedException(
            $"Provider '{dialect.ProviderName}' full-text search requires {nameof(RelationalFullTextTarget)} support.");

    /// <summary>
    /// Returns the SQL statement to rebuild the lexical index from table rows, or <see langword="null"/> when the
    /// store maintains the index automatically via a stored generated column.
    /// </summary>
    string? BuildRebuildSql<TEntity, TKey>(
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalLexicalDefinition lexical)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull =>
        BuildRebuildSql(
            new RelationalFullTextTarget(
                plan.Table,
                plan.QualifiedTable,
                plan.SelectQualified(plan.QualifiedTable),
                plan.IdentityRoots),
            lexical);

    /// <summary>Returns the SQL statement to rebuild the lexical index from a <see cref="RelationalFullTextTarget"/>.</summary>
    string? BuildRebuildSql(
        RelationalFullTextTarget target,
        RelationalLexicalDefinition lexical) => null;

    /// <summary>
    /// Returns the SQL scalar query that counts indexed rows, or <see langword="null"/> when every row is covered as
    /// soon as the index exists.
    /// </summary>
    string? BuildIndexedCountSql<TEntity, TKey>(
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalLexicalDefinition lexical)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull =>
        BuildIndexedCountSql(
            new RelationalFullTextTarget(
                plan.Table,
                plan.QualifiedTable,
                plan.SelectQualified(plan.QualifiedTable),
                plan.IdentityRoots),
            lexical);

    /// <summary>Returns the SQL scalar query that counts indexed rows against a <see cref="RelationalFullTextTarget"/>.</summary>
    string? BuildIndexedCountSql(
        RelationalFullTextTarget target,
        RelationalLexicalDefinition lexical) => null;

    /// <summary>Returns <see langword="true"/> when a transient schema/vtable error should be retried.</summary>
    bool ShouldRetry(Exception exception, int attempt);

    /// <summary>Formats the corrective <see cref="NotSupportedException"/> message when the lexical index is absent.</summary>
    string FormatMissingIndexError(
        Type entityType,
        string source,
        string provider,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical);
}
