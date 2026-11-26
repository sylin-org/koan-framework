using Koan.Data.Abstractions;
using Koan.Data.Relational.Ado;

namespace Koan.Data.Relational.Execution;

/// <summary>
/// Execution-level SQL formatting, parameter binding, and transaction-fence hooks for
/// <see cref="RelationalRepositoryBase{TEntity, TKey}"/>. Default implementations express standard ANSI/SQLite-like
/// behavior; connectors override only the clauses where their engine diverges.
/// </summary>
public interface IRelationalRepositoryDialect
{
    string ParameterPrefix => "@";
    bool StripParameterSigil => false;
    Func<object?, object?>? NormalizeParameter => null;

    string? RowAlias => null;
    bool ConditionalUpdateUsesRowAlias => false;
    bool ConditionalDeleteUsesRowAlias => false;

    string CountExpression => "COUNT(1)";
    string FastClearVerb => "DELETE FROM";

    bool SupportsSavepoints => true;
    string SavepointSql(string name) => $"SAVEPOINT {name}";
    string RollbackSavepointSql(string name) => $"ROLLBACK TO SAVEPOINT {name}";
    string? ReleaseSavepointSql(string name) => $"RELEASE SAVEPOINT {name}";

    int MaximumIdentityTerms => int.MaxValue;

    string LimitOne(string sql) => $"{sql} LIMIT 1";
    string PageClause(int offset, int pageSize) => $"LIMIT {pageSize} OFFSET {offset}";
    string FormatOrderTerm(string expr, bool desc) => $"{expr} {(desc ? "DESC" : "ASC")}";
    string FormatWhereClause(string whereSql) => whereSql;
    string QualifyConditionForWrite(string cond, string qualifiedTable) => cond;

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="ids"/> can be packed into one unbounded set parameter
    /// (for example SQLite <c>json_each</c> or PostgreSQL <c>= ANY</c>) without chunking against parameter limits.
    /// </summary>
    bool CanBindUnboundedIdentitySet<TEntity, TKey>(
        RelationalEntityPlan<TEntity, TKey> plan,
        IReadOnlyList<TKey> ids)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull => false;

    /// <summary>
    /// Formats a store-native identity-set predicate for <paramref name="ids"/>, or returns <see langword="null"/>
    /// to fall back to the shared OR-of-AND per-key predicate.
    /// </summary>
    string? FormatIdentitySet<TEntity, TKey>(
        RelationalEntityPlan<TEntity, TKey> plan,
        IReadOnlyList<TKey> ids,
        string prefix,
        SqlParameters parameters)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull => null;

    /// <summary>
    /// Validates raw SQL passed to <c>QueryRaw</c>, <c>CountRaw</c>, or read-labelled <c>ExecuteSql</c>.
    /// </summary>
    void ValidateRawRead(string sql, bool isPredicateFragment)
    {
        RawSql.RequireSingleStatement(sql);
        if (isPredicateFragment)
            RawSql.RequireBalancedParentheses(sql);
    }
}

internal sealed class DefaultRelationalRepositoryDialect : IRelationalRepositoryDialect
{
    internal static DefaultRelationalRepositoryDialect Instance { get; } = new();
}
