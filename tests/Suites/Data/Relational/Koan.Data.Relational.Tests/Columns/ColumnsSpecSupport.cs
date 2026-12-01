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

    /// <summary>The smallest dialect a <see cref="RelationalEntityPlan{TEntity, TKey}"/> needs: names, not SQL.</summary>
    internal sealed class SpecDialect : IRelationalMappingDialect
    {
        public string Read(PhysicalPath path, MappingValueShape shape, Type physicalType) => $"read({path})";
        public string QuoteIdent(string ident) => $"\"{ident}\"";
        public string EscapeLike(string fragment) => fragment;
        public string Parameter(int index) => $"@p{index}";
        public string JsonArrayContains(string columnSql, string parameter) => $"contains({columnSql},{parameter})";
        public string JsonArrayLength(string columnSql) => $"length({columnSql})";
        public string JsonArrayElementLike(string columnSql, string patternParameter, string literalParameter) =>
            $"elementlike({columnSql},{patternParameter},{literalParameter})";
    }

    /// <summary>A concrete plan over any compiled map, with no store of its own.</summary>
    internal sealed class SpecPlan<TEntity, TKey>(Koan.Data.Core.MappingPlan mapping)
        : RelationalEntityPlan<TEntity, TKey>(mapping, Scopes, new SpecDialect(), qualifier: null)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull;
}
