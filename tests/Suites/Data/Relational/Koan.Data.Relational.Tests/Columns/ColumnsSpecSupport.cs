using Koan.Core.Scope;
using Koan.Data.Abstractions;
using Koan.Data.Core.Scope;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Relational.Tests.Columns;

/// <summary>Builds the fake catalogs and binder requests the Columns specs share (DATA-0183).</summary>
internal static class ColumnsSpecSupport
{
    internal const string Source = "Legacy";
    internal const string Provider = "spec";
    internal const string Table = "customers";

    private static readonly DataScopePlan Scopes = new(ScopePlan.Empty);

    internal static RelationalColumnState Column(
        string name,
        RelationalColumnFamily family,
        bool nullable = true,
        bool generated = false,
        bool projected = false,
        bool? hasDefault = true,
        string? native = null) =>
        new(name, nullable, generated, projected, native ?? family.ToString().ToUpperInvariant())
        {
            Family = family,
            HasDefault = hasDefault
        };

    internal static RelationalTableShape Catalog(IReadOnlyList<string> primaryKey, params RelationalColumnState[] columns) =>
        new(columns.ToDictionary(static column => column.Name, static column => (RelationalColumnState?)column, StringComparer.Ordinal),
            primaryKey);

    internal static RelationalColumnsResolution Resolve<TEntity>(
        RelationalTableShape? catalog,
        bool reportMode = true,
        RelationalSchemaMatchingMode matching = RelationalSchemaMatchingMode.Relaxed,
        RelationalForeignValueRules? rules = null,
        bool jsonTextQueryable = false)
        where TEntity : class
    {
        var key = RelationalColumnsMapping.KeyPropertyOf(typeof(TEntity))
                  ?? throw new InvalidOperationException($"{typeof(TEntity).Name} needs a key for this spec.");
        return RelationalColumnsMapping.Resolve(new RelationalColumnsRequest(
            typeof(TEntity),
            key.PropertyType,
            Source,
            StorageAddress.From(Table),
            catalog,
            rules ?? RelationalForeignValueRules.Default,
            jsonTextQueryable,
            Scopes.For(typeof(TEntity)),
            matching,
            reportMode)
        {
            Provider = Provider,
            Table = new RelationalTableDefinition("main", Table, [], []),
            Container = Table
        });
    }

    /// <summary>The smallest dialect a <see cref="RelationalBoundModel{TEntity, TKey}"/> needs: names, not SQL.</summary>
    internal sealed class SpecDialect : TestJsonRelationalDialect;

    /// <summary>A concrete bound model over any compiled map, with no store of its own.</summary>
    internal static RelationalBoundModel<TEntity, TKey> BoundModel<TEntity, TKey>(
        Koan.Data.Core.MappingPlan mapping,
        RelationalColumnsBinding? columns = null,
        RelationalRowTransform<TEntity>? rowTransform = null)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull =>
        new(mapping, Scopes, new SpecDialect(), columns, rowTransform);
}
