using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Relational.Execution;

namespace Koan.Data.Relational;

/// <summary>
/// Framework-derived SQL spellings, capability claims, and <see cref="FilterSupport"/> computed once from an
/// <see cref="IRelationalDialect"/> and its declared relational capability interfaces (Rel §2, §4).
/// </summary>
public static class RelationalDialectExtensions
{
    private static readonly IReadOnlySet<FilterOperator> ScalarOps = new HashSet<FilterOperator>
    {
        FilterOperator.Eq, FilterOperator.Ne,
        FilterOperator.Gt, FilterOperator.Gte, FilterOperator.Lt, FilterOperator.Lte,
        FilterOperator.In, FilterOperator.Nin,
        FilterOperator.StartsWith, FilterOperator.EndsWith, FilterOperator.Contains,
        FilterOperator.Exists,
    };

    internal static readonly IReadOnlySet<FilterOperator> CollectionOps = new HashSet<FilterOperator>
    {
        FilterOperator.Has, FilterOperator.HasAny, FilterOperator.HasAll,
        FilterOperator.HasNone, FilterOperator.Size, FilterOperator.HasContains,
    };

    private static readonly IReadOnlySet<FilterOperator> EmptyOps = new HashSet<FilterOperator>();

    public static string ParameterPrefix(this IRelationalDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        return dialect.Parameter(0).StartsWith('$') ? "$" : "@";
    }

    public static string CountExpression(this IRelationalDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        return dialect.Select == SelectShape.Top ? "COUNT_BIG(1)" : "COUNT(1)";
    }

    public static string LimitOne(this IRelationalDialect dialect, string sql)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(sql);
        return dialect.Select switch
        {
            SelectShape.Top => sql.StartsWith("SELECT ", StringComparison.OrdinalIgnoreCase)
                ? "SELECT TOP (1) " + sql["SELECT ".Length..]
                : sql,
            SelectShape.Rows => $"{sql} ROWS 1",
            _ => $"{sql} LIMIT 1"
        };
    }

    public static string PageClause(this IRelationalDialect dialect, int offset, int pageSize)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        return dialect.Select switch
        {
            SelectShape.Top => $"OFFSET {offset} ROWS FETCH NEXT {pageSize} ROWS ONLY",
            SelectShape.Rows => $"ROWS {offset + 1} TO {offset + pageSize}",
            _ => $"LIMIT {pageSize} OFFSET {offset}"
        };
    }

    public static string FormatOrderTerm(this IRelationalDialect dialect, string expr, bool descending)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        if (dialect.OrdersNullsFirstAscending)
            return $"{expr} {(descending ? "DESC" : "ASC")}";
        return descending ? $"{expr} DESC NULLS LAST" : $"{expr} ASC NULLS FIRST";
    }

    public static string QualifyColumn(this IRelationalDialect dialect, string columnName, string? rowQualifier = null)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentException.ThrowIfNullOrEmpty(columnName);
        var quoted = dialect.Quote(new ColumnName(columnName)).Quoted;
        return string.IsNullOrEmpty(rowQualifier) ? quoted : $"{rowQualifier}.{quoted}";
    }

    public static string ReadPath(
        this IRelationalDialect dialect,
        PhysicalPath path,
        MappingValueShape shape,
        Type physicalType,
        string? rowQualifier = null)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(path);
        if (dialect is IRelationalJsonPaths json)
            return json.Read(path, shape, physicalType, rowQualifier);
        if (!path.IsNested)
            return dialect.QualifyColumn(path.Name, rowQualifier);
        throw new NotSupportedException(
            $"Provider '{dialect.ProviderName}' does not implement {nameof(IRelationalJsonPaths)} to read nested path '{path}'.");
    }

    public static string FastClearSql(this IRelationalDialect dialect, string qualifiedTable)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        return dialect is IRelationalFastClear
            ? $"TRUNCATE TABLE {qualifiedTable}"
            : $"DELETE FROM {qualifiedTable}";
    }

    /// <summary>Derives relational <see cref="DataCapabilities"/> claims directly from the provider's interfaces.</summary>
    public static void DescribeClaims(IRelationalDialect provider, IDataClaims claims, bool? heldTransactionOverride = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(claims);

        claims.Capability(DataCapabilityIds.Persistency);
        claims.Capability(DataCapabilityIds.QueryLinq);
        claims.Capability(DataCapabilityIds.QueryString);
        claims.Capability(DataCapabilityIds.QueryProviderBoundedPaging);
        claims.Capability(DataCapabilityIds.QueryFilter);
        claims.Capability(DataCapabilityIds.QueryFilterExecution);
        if (provider is IRelationalFastCount)
            claims.Capability(DataCapabilityIds.QueryFastCount);
        if (provider is IRelationalFullText)
            claims.Capability(DataCapabilityIds.QueryLexical);

        claims.Capability(DataCapabilityIds.WriteBulkUpsert);
        claims.Capability(DataCapabilityIds.WriteBulkDelete);
        claims.Capability(DataCapabilityIds.WriteAtomicBatch);
        claims.Capability(DataCapabilityIds.WriteAtomicCommit);
        if (heldTransactionOverride ?? provider is IRelationalHoldLock)
            claims.Capability(DataCapabilityIds.WriteHeldTransaction);
        if (provider is IRelationalMutationOutcome)
            claims.Capability(DataCapabilityIds.WriteMutationOutcomes);
        if (provider is IRelationalFastClear)
            claims.Capability(DataCapabilityIds.WriteFastRemove);
        claims.Capability(DataCapabilityIds.WriteConditionalReplace);
        claims.Capability(DataCapabilityIds.WriteConditionalDelete);
        claims.Capability(DataCapabilityIds.WriteInsertOnly);

        claims.Capability(DataCapabilityIds.IsolationRowScoped);
        claims.Capability(DataCapabilityIds.IsolationContainerScoped);
        claims.Capability(DataCapabilityIds.IsolationDatabaseScoped);
    }

    /// <summary>Derives relational <see cref="FilterSupport"/> from the provider's interfaces and <see cref="StoreProfile.MaxParameters"/>.</summary>
    public static FilterSupport FilterSupportOf(IRelationalDialect provider) =>
        FilterSupportOf(provider, provider?.Store.MaxParameters);

    /// <summary>Derives relational <see cref="FilterSupport"/> from the provider's interfaces and the statement parameter limit in force.</summary>
    public static FilterSupport FilterSupportOf(IRelationalDialect provider, int? maxParameters)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var json = provider as IRelationalJsonPaths;
        var deepJson = json is { MaxDepth: > 1 };
        int? maxSetMembers = provider is IRelationalSetParameter
            ? null
            : maxParameters is { } max
                ? Math.Max(1, max - Math.Min(100, max / 10))
                : null;

        return new FilterSupport(
            ScalarOperators: ScalarOps,
            CollectionOperators: deepJson ? CollectionOps : EmptyOps,
            NestedPaths: deepJson,
            IgnoreCase: false)
        {
            MaximumSetMembers = maxSetMembers
        };
    }
}
