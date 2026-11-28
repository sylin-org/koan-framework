using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Relational.Execution;

/// <summary>
/// Store-specific SQL grammar for full-text search, index rebuild, indexed-row counting, transient retry, and
/// missing-index diagnostics used by <see cref="RelationalRepositoryBase{TEntity, TKey}"/>.
/// </summary>
public interface IRelationalFullTextDialect
{
    /// <summary>
    /// Whether <see cref="BuildSearchSql{TEntity, TKey}"/> populates <c>koan_snippet</c> natively when
    /// <see cref="LexicalQuery.Snippet"/> is requested. When <see langword="false"/>, snippets remain
    /// <see langword="null"/> at the repository layer so <c>Koan.Data.Core</c> can synthesize them.
    /// </summary>
    bool HasNativeSnippet { get; }

    /// <summary>
    /// Builds the ranked lexical search query, appending any dialect-specific lexical parameters to
    /// <paramref name="parameters"/> (which already holds any positional <c>@p0..@pn</c> parameters for
    /// <paramref name="whereSql"/>). The query must project <c>plan.Select</c>, <c>koan_score</c>, and
    /// (when <see cref="HasNativeSnippet"/> is true and <see cref="LexicalQuery.Snippet"/> is set) <c>koan_snippet</c>.
    /// </summary>
    string BuildSearchSql<TEntity, TKey>(
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalLexicalDefinition lexical,
        LexicalQuery query,
        string? whereSql,
        SqlParameters parameters,
        IRelationalRepositoryDialect repositoryDialect)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull;

    /// <summary>
    /// Returns the SQL statement to rebuild the lexical index from table rows, or <see langword="null"/> when the
    /// store computes the index automatically via a stored generated column.
    /// </summary>
    string? BuildRebuildSql<TEntity, TKey>(
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalLexicalDefinition lexical)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull;

    /// <summary>
    /// Returns the SQL scalar query that counts indexed rows, or <see langword="null"/> when every row is covered as
    /// soon as the index exists.
    /// </summary>
    string? BuildIndexedCountSql<TEntity, TKey>(
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalLexicalDefinition lexical)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull;

    /// <summary>
    /// Returns <see langword="true"/> when a transient schema/vtable initialization error should be retried on a fresh
    /// session for the zero-based <paramref name="attempt"/>.
    /// </summary>
    bool ShouldRetry(Exception exception, int attempt);

    /// <summary>Formats the corrective <see cref="NotSupportedException"/> message when the lexical index is absent.</summary>
    string FormatMissingIndexError(
        Type entityType,
        string source,
        string provider,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical);
}
