using System.Collections;
using System.Globalization;
using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Core.Facets;

/// <summary>
/// Describes a facet dimension on <typeparamref name="TEntity"/> for store-level leave-one-out
/// <c>FacetCounts</c> computation.
/// </summary>
public sealed class FacetDimension<TEntity>
    where TEntity : class
{
    public FacetDimension(
        Func<TEntity, string?> selector,
        Filter? activeFilter = null,
        FieldPath? fieldPath = null,
        bool hierarchicalDotRollups = false)
    {
        Selector = selector ?? throw new ArgumentNullException(nameof(selector));
        ActiveFilter = activeFilter;
        FieldPath = fieldPath;
        HierarchicalDotRollups = hierarchicalDotRollups;
    }

    public FacetDimension(
        Func<TEntity, IEnumerable<string>> selector,
        Filter? activeFilter = null,
        FieldPath? fieldPath = null,
        bool hierarchicalDotRollups = false)
    {
        MultiSelector = selector ?? throw new ArgumentNullException(nameof(selector));
        ActiveFilter = activeFilter;
        FieldPath = fieldPath;
        HierarchicalDotRollups = hierarchicalDotRollups;
    }

    public FacetDimension(
        FieldPath fieldPath,
        Filter? activeFilter = null,
        bool hierarchicalDotRollups = false)
    {
        FieldPath = fieldPath ?? throw new ArgumentNullException(nameof(fieldPath));
        ActiveFilter = activeFilter;
        HierarchicalDotRollups = hierarchicalDotRollups;
    }

    public Func<TEntity, string?>? Selector { get; }
    public Func<TEntity, IEnumerable<string>>? MultiSelector { get; }
    public FieldPath? FieldPath { get; }
    public Filter? ActiveFilter { get; }
    public bool HierarchicalDotRollups { get; }

    public static FacetDimension<TEntity> Single(
        Func<TEntity, string?> selector,
        Filter? activeFilter = null,
        FieldPath? fieldPath = null,
        bool hierarchicalDotRollups = false)
        => new(selector, activeFilter, fieldPath, hierarchicalDotRollups);

    public static FacetDimension<TEntity> Many(
        Func<TEntity, IEnumerable<string>> selector,
        Filter? activeFilter = null,
        FieldPath? fieldPath = null,
        bool hierarchicalDotRollups = false)
        => new(selector, activeFilter, fieldPath, hierarchicalDotRollups);

    public static FacetDimension<TEntity> ForField(
        FieldPath fieldPath,
        Filter? activeFilter = null,
        bool hierarchicalDotRollups = false)
        => new(fieldPath, activeFilter, hierarchicalDotRollups);

    internal void Register(string group, BitsetFacetIndexBuilder<TEntity> builder)
    {
        if (MultiSelector is not null)
        {
            builder.FacetMany(group, MultiSelector, HierarchicalDotRollups);
            return;
        }

        if (Selector is not null)
        {
            if (HierarchicalDotRollups)
                builder.FacetMany(group, entity => SingleAsSequence(Selector(entity)), hierarchicalDotRollups: true);
            else
                builder.Facet(group, Selector);
            return;
        }

        var resolved = FieldPathResolver.Resolve(typeof(TEntity), FieldPath!);
        if (resolved.TargetsCollection)
        {
            builder.FacetMany(group, entity => ReadCollection(resolved, entity), HierarchicalDotRollups);
        }
        else if (HierarchicalDotRollups)
        {
            builder.FacetMany(group, entity => SingleAsSequence(ReadScalar(resolved, entity)), hierarchicalDotRollups: true);
        }
        else
        {
            builder.Facet(group, entity => ReadScalar(resolved, entity));
        }
    }

    private static IEnumerable<string> SingleAsSequence(string? value)
    {
        if (!string.IsNullOrEmpty(value))
            yield return value;
    }

    private static string? ReadScalar(ResolvedField resolved, TEntity entity)
    {
        var value = resolved.GetValue(entity);
        return value switch
        {
            null => null,
            string s => s,
            _ => Convert.ToString(value, CultureInfo.InvariantCulture)
        };
    }

    private static IEnumerable<string> ReadCollection(ResolvedField resolved, TEntity entity)
    {
        if (resolved.GetValue(entity) is not IEnumerable seq)
            yield break;

        foreach (var item in seq)
        {
            var text = item switch
            {
                null => null,
                string s => s,
                _ => Convert.ToString(item, CultureInfo.InvariantCulture)
            };
            if (!string.IsNullOrEmpty(text))
                yield return text;
        }
    }
}
