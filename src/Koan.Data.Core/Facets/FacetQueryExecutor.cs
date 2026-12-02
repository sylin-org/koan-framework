using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Core.Facets;

/// <summary>
/// Shared store-level leave-one-out facet count executor consumed by <see cref="Data{TEntity, TKey}"/>
/// and <see cref="EntityModelExtensions"/>.
/// </summary>
internal static class FacetQueryExecutor
{
    public static async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>>> Execute<TEntity>(
        Func<QueryDefinition, CancellationToken, Task<IReadOnlyList<TEntity>>> queryItems,
        Filter? baseFilter,
        IReadOnlyDictionary<string, FacetDimension<TEntity>> dimensions,
        IReadOnlyDictionary<string, string?>? activeSelections,
        CancellationToken ct)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(queryItems);
        ArgumentNullException.ThrowIfNull(dimensions);
        ct.ThrowIfCancellationRequested();

        if (dimensions.Count == 0)
            return new Dictionary<string, IReadOnlyDictionary<string, int>>(StringComparer.Ordinal);

        var orderedGroups = dimensions.Keys.ToArray();
        var pushableFilters = new Dictionary<string, Filter>(StringComparer.Ordinal);
        var selectorSelections = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        foreach (var group in orderedGroups)
        {
            var dim = dimensions[group] ?? throw new ArgumentNullException(nameof(dimensions), $"Facet dimension '{group}' cannot be null.");
            if (dim.ActiveFilter is not null)
            {
                pushableFilters[group] = dim.ActiveFilter;
                continue;
            }

            if (activeSelections is not null &&
                activeSelections.TryGetValue(group, out var rawSelection) &&
                !string.IsNullOrEmpty(rawSelection))
            {
                if (dim.FieldPath is not null && !dim.HierarchicalDotRollups && !(rawSelection.Length > 1 && rawSelection[0] == '!'))
                {
                    var resolved = FieldPathResolver.Resolve(typeof(TEntity), dim.FieldPath);
                    var op = resolved.TargetsCollection ? FilterOperator.Has : FilterOperator.Eq;
                    pushableFilters[group] = new FieldFilter(dim.FieldPath, op, FilterValue.Of(rawSelection));
                }
                else
                {
                    selectorSelections[group] = [rawSelection];
                }
            }
        }

        // When every active constraint lowers to a structured Filter, push down distinct leave-one-out
        // filters directly to the backing store (deduplicated via structural Filter.Equivalent).
        if (selectorSelections.Count == 0)
        {
            return await ExecutePushedDown(queryItems, baseFilter, dimensions, orderedGroups, pushableFilters, ct)
                .ConfigureAwait(false);
        }

        return await ExecuteInMemoryBitset(queryItems, baseFilter, dimensions, orderedGroups, pushableFilters, selectorSelections, ct)
            .ConfigureAwait(false);
    }

    private static async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>>> ExecutePushedDown<TEntity>(
        Func<QueryDefinition, CancellationToken, Task<IReadOnlyList<TEntity>>> queryItems,
        Filter? baseFilter,
        IReadOnlyDictionary<string, FacetDimension<TEntity>> dimensions,
        string[] orderedGroups,
        Dictionary<string, Filter> pushableFilters,
        CancellationToken ct)
        where TEntity : class
    {
        var buckets = new List<(Filter? Filter, List<string> Groups)>();

        foreach (var group in orderedGroups)
        {
            var leaveOneOut = baseFilter;
            foreach (var other in orderedGroups)
            {
                if (string.Equals(other, group, StringComparison.Ordinal)) continue;
                if (pushableFilters.TryGetValue(other, out var otherFilter))
                    leaveOneOut = Filter.And(leaveOneOut, otherFilter);
            }

            var placed = false;
            foreach (var bucket in buckets)
            {
                if (Filter.Equivalent(bucket.Filter, leaveOneOut))
                {
                    bucket.Groups.Add(group);
                    placed = true;
                    break;
                }
            }
            if (!placed)
                buckets.Add((leaveOneOut, [group]));
        }

        var result = new Dictionary<string, IReadOnlyDictionary<string, int>>(orderedGroups.Length, StringComparer.Ordinal);
        foreach (var (filter, groups) in buckets)
        {
            var query = filter is null ? QueryDefinition.All : QueryDefinition.All.Where(filter);
            var rows = await queryItems(query, ct).ConfigureAwait(false);
            var index = BitsetFacetIndex.Build(rows, builder =>
            {
                foreach (var group in groups)
                    dimensions[group].Register(group, builder);
            });
            var eval = index.Evaluate();
            foreach (var group in groups)
                result[group] = eval.DisjunctiveCounts[group];
        }

        return result;
    }

    private static async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>>> ExecuteInMemoryBitset<TEntity>(
        Func<QueryDefinition, CancellationToken, Task<IReadOnlyList<TEntity>>> queryItems,
        Filter? baseFilter,
        IReadOnlyDictionary<string, FacetDimension<TEntity>> dimensions,
        string[] orderedGroups,
        Dictionary<string, Filter> pushableFilters,
        Dictionary<string, IReadOnlyList<string>> selectorSelections,
        CancellationToken ct)
        where TEntity : class
    {
        var query = baseFilter is null ? QueryDefinition.All : QueryDefinition.All.Where(baseFilter);
        var rows = await queryItems(query, ct).ConfigureAwait(false);

        var index = BitsetFacetIndex.Build(rows, builder =>
        {
            foreach (var group in orderedGroups)
                dimensions[group].Register(group, builder);
        });

        Dictionary<string, ulong[]>? extraMasks = null;
        if (pushableFilters.Count > 0 && rows.Count > 0)
        {
            var wordCount = (rows.Count + 63) >> 6;
            extraMasks = new Dictionary<string, ulong[]>(pushableFilters.Count, StringComparer.Ordinal);
            foreach (var (group, filter) in pushableFilters)
            {
                var predicate = InMemoryFilterEvaluator.Compile<TEntity>(filter);
                var mask = new ulong[wordCount];
                for (var i = 0; i < rows.Count; i++)
                {
                    if (predicate(rows[i]))
                        mask[i >> 6] |= 1UL << (i & 63);
                }
                extraMasks[group] = mask;
            }
        }

        var bitsetQuery = new BitsetFacetQuery
        {
            Selections = selectorSelections
        };

        return index.EvaluateCore(bitsetQuery, null, extraMasks).DisjunctiveCounts;
    }
}
