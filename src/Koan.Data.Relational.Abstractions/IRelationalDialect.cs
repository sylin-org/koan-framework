using System.Data.Common;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Relational;

/// <summary>
/// The single relational dialect and provider contract (ARCH-0151, Rel §2). Replaces <c>ILinqSqlDialect</c>,
/// <c>IRelationalMappingDialect</c>, <c>IRelationalRepositoryDialect</c>, and <c>IRelationalStoreFeatures</c>.
/// Optional store capabilities are declared via the interfaces in <c>RelationalCapabilities.cs</c> rather than
/// <c>Supports*</c> flags.
/// </summary>
public interface IRelationalDialect
{
    /// <summary>Provider identifier surfaced in readiness reports, errors, and capability diagnostics.</summary>
    string ProviderName { get; }

    /// <summary>Data store profile (physical key limits, writer concurrency, failure map, max statement parameters).</summary>
    StoreProfile Store { get; }

    SqlName Quote(ContainerName name);
    SqlName Quote(ColumnName name);
    SqlName Quote(IndexName name);

    /// <summary>Quotes a bare relational identifier using the dialect's column delimiter.</summary>
    string QuoteIdent(string identifier) => Quote(new ColumnName(identifier)).Quoted;

    /// <summary>Formats a positional statement parameter placeholder (e.g., <c>@p0</c>, <c>$p0</c>).</summary>
    string Parameter(int ordinal);

    SelectShape Select { get; }
    UpsertShape Upsert { get; }
    ReturnShape Return { get; }

    /// <summary>Whether ascending ORDER BY places NULLs first without an explicit <c>NULLS FIRST/LAST</c> clause.</summary>
    bool OrdersNullsFirstAscending { get; }

    string EscapeLike(string fragment);

    /// <summary>
    /// SQL answering an ordinal, case-sensitive scalar string match (<see cref="FilterOperator.StartsWith"/>,
    /// <see cref="FilterOperator.EndsWith"/>, or <see cref="FilterOperator.Contains"/>).
    /// </summary>
    string StringMatch(SqlOperand column, FilterOperator op, string value, Func<object?, string> bind)
    {
        var escaped = EscapeLike(value);
        var pattern = op switch
        {
            FilterOperator.StartsWith => escaped + "%",
            FilterOperator.EndsWith => "%" + escaped,
            FilterOperator.Contains => "%" + escaped + "%",
            _ => throw new NotSupportedException($"Operator '{op}' is not a scalar string match.")
        };
        return $"({column.Sql} LIKE {bind(pattern)} ESCAPE '\\')";
    }

    /// <summary>Session statement that puts a read-only raw query session into read-only mode.</summary>
    string ReadOnlyBegin { get; }

    /// <summary>Optional session statement restoring connection state after a read-only session inside a held unit.</summary>
    string? ReadOnlyEnd => null;

    /// <summary>Whether <see cref="ReadOnlyBegin"/> scopes to a transaction rather than the connection.</summary>
    bool ReadOnlyRequiresTransaction => true;

    /// <summary>Native SQL column type spelling for <paramref name="column"/>.</summary>
    string StoreType(RelationalColumnDefinition column);

    /// <summary>Neutral relational column family represented by <paramref name="nativeType"/>.</summary>
    RelationalColumnFamily FamilyOf(string nativeType);

    /// <summary>Converts a CLR value before binding it as a driver command parameter.</summary>
    object? Bind(object? value, Type physicalType) => value;

    /// <summary>
    /// Encodes a CLR scalar into its canonical persisted/comparable form on framework-managed or explicitly-mapped
    /// columns (DATA-0100 / DATA-0136). Skipped on foreign (Columns-layout) tables where codecs own conversion.
    /// </summary>
    object? EncodeScalar(object? value) => value;

    /// <summary>Normalizes a non-null raw column value returned by the driver's reader before hydration.</summary>
    object? Read(object? raw, Type physicalType) => raw;

    /// <summary>Reads a non-null column value from <paramref name="reader"/> at <paramref name="ordinal"/>.</summary>
    object? ReadColumn(DbDataReader reader, int ordinal) => Read(reader.GetValue(ordinal), typeof(object));

    /// <summary>Whether the driver executes semicolon-joined multi-statement batches in a single command.</summary>
    bool SupportsBatchedStatements => true;

    /// <summary>Driver parameter binding rules when reading/writing foreign (Columns-layout) tables.</summary>
    RelationalForeignValueRules ForeignValues => RelationalForeignValueRules.Default;

    /// <summary>Whether values of <paramref name="physicalType"/> can serve as an index key in this store.</summary>
    bool CanIndexKey(Type physicalType) => true;

    /// <summary>Whether ADO parameter names omit the leading sigil (<c>$</c> / <c>@</c>) when added to <c>DbCommand.Parameters</c>.</summary>
    bool StripParameterSigil => false;
}
