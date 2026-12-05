using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Core.Scope;
using Koan.Data.Relational;

namespace Koan.Data.Connector.Sqlite.Runtime;

/// <summary>
/// SQLite has no qualifier above the table. It differs from its siblings in two places: reads address columns
/// through a named subquery, and scalars are written in DATA-0100's order-preserving form.
/// </summary>
internal sealed class SqliteEntityPlan<TEntity, TKey> : RelationalEntityPlan<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    internal SqliteEntityPlan(MappingPlan mapping, IRelationalDialect dialect, DataScopePlan scope)
        : base(mapping, scope, dialect, qualifier: null)
    {
        if (mapping.Container.Namespace.Count > 1 ||
            mapping.Container.Namespace.Count == 1 &&
            !string.Equals(mapping.Container.Namespace[0], "main", StringComparison.OrdinalIgnoreCase))
            throw new MappingCompilationException(mapping.Source, mapping.EntityType,
                "SQLite mappings support the empty namespace or 'main'.");

        foreach (var identity in mapping.Identity.Parts)
        {
            var binding = mapping.Bindings.Single(candidate => candidate.Id == identity.Id);
            if (binding.PhysicalPath.IsNested || binding.Shape != MappingValueShape.Scalar)
                throw new MappingCompilationException(mapping.Source, mapping.EntityType,
                    "SQLite identity components require scalar physical names.");
        }
    }

    /// <summary>
    /// Every statement this adapter writes aliases the table <c>koan_row</c> and addresses columns through it,
    /// including the expressions <see cref="SqliteProvider.Read"/> produces. A SELECT list is the one place the
    /// alias is redundant — one table is in scope, so a bare column resolves either way, and the suite passes
    /// without it. It is spelled here anyway so that every column reference in the adapter reads alike.
    /// </summary>
    protected override string Project(string root) => $"koan_row.{Dialect.QuoteIdent(root)}";

    /// <summary>
    /// A scalar written to a real column, in the order-preserving form DATA-0100 defines. The same function encodes a
    /// filter comparand on that column (<see cref="RelationalEntityPlan{TEntity,TKey}.Filter"/>) and an
    /// identity key bound to it, so a query, a Get and a Delete compare like for like with what was written
    /// (DATA-0136). A document column is encoded by the codec's converters instead.
    /// </summary>
    protected override object? EncodeScalar(object? value) => ComparableScalarEncoding.EncodeComparand(value);
}
