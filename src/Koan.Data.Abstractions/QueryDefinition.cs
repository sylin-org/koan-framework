using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sorting;

namespace Koan.Data.Abstractions;

/// <summary>
/// The single, structured description of an entity query — the one value object that flows
/// from the entity-first facade / web layer to a repository, replacing both the untyped
/// <c>object? query</c> slot and the former <c>DataQueryOptions</c>. It bundles every query
/// axis: the <see cref="Filter"/> (normalized AST), the window (<see cref="Sort"/>, <see cref="Seek"/> and the take,
/// pagination with its <see cref="TakeKind"/>), <see cref="Partition"/>, and count strategy.
///
/// <para>The window is one unit (READ-WINDOW §3, rule 1): the store that receives it judges the order, the seek and the
/// take together, or it is not sent at all (<see cref="Sorting.WindowSupport"/>). The seek is not part of
/// <see cref="Filter"/>, so a store can never be asked to compare a key it does not also order by.</para>
///
/// Being a record, the seven hand-rolled <c>With*</c> copiers of the old options class collapse
/// into <c>with</c> expressions; the fluent helpers below are thin wrappers for the common shapes.
/// A null <see cref="Filter"/> means "match all".
/// </summary>
public sealed record QueryDefinition
{
    /// <summary>An unconstrained query (no filter, sort, projection, or pagination).</summary>
    public static QueryDefinition All { get; } = new();

    public Filter? Filter { get; init; }
    public IReadOnlyList<SortSpec> Sort { get; init; } = Array.Empty<SortSpec>();
    public IReadOnlyList<FieldPath>? Select { get; init; }
    public int? Page { get; init; }
    public int? PageSize { get; init; }
    public string? Partition { get; init; }
    /// <summary>
    /// The window's seek: read the rows strictly after this key in <see cref="Sort"/>, which is total (it ends with the
    /// identity). Null reads from the start. A seek is read from its first row: it carries no page number.
    /// </summary>
    public WindowSeek? Seek { get; init; }
    /// <summary>Whether the take is the caller's result or one batch of a continuation (READ-WINDOW §3, rule 2).</summary>
    public WindowTake TakeKind { get; init; }
    /// <summary>
    /// Requested total-count strategy. A null value means the query caller does not need a total;
    /// adapters must not issue count work merely because pagination is present.
    /// </summary>
    public CountStrategy? CountStrategy { get; init; }

    public bool HasFilter => Filter is not null;
    public bool HasSort => Sort.Count > 0;
    public bool HasSelect => Select is { Count: > 0 };
    public bool HasPagination => Page is > 0 && PageSize is > 0;
    /// <summary>True when the definition carries a window: an order, a seek or a take.</summary>
    public bool HasWindow => HasSort || HasPagination || Seek is not null;

    public int EffectivePage(int fallback = 1) => Page is > 0 ? Page.Value : fallback;
    public int EffectivePageSize(int fallback = 50) => PageSize is > 0 ? PageSize.Value : fallback;
    /// <summary>
    /// Returns the zero-based provider offset and rejects a range that cannot be represented by the
    /// current Int32 Skip/OFFSET contract.
    /// </summary>
    public int EffectiveOffset()
    {
        if (!HasPagination) return 0;
        var offset = ((long)EffectivePage() - 1L) * EffectivePageSize();
        if (offset > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(Page), Page,
                "The requested page exceeds the supported provider offset range.");
        return (int)offset;
    }

    public QueryDefinition Where(Filter? filter) => this with { Filter = filter };
    public QueryDefinition WithSort(IReadOnlyList<SortSpec> sort) => this with { Sort = sort ?? Array.Empty<SortSpec>() };
    public QueryDefinition WithSelect(IReadOnlyList<FieldPath>? fields)
        => this with { Select = fields is { Count: > 0 } ? fields : null };
    public QueryDefinition WithPagination(int page, int pageSize)
    {
        if (page <= 0) throw new ArgumentOutOfRangeException(nameof(page));
        if (pageSize <= 0) throw new ArgumentOutOfRangeException(nameof(pageSize));
        var paged = this with { Page = page, PageSize = pageSize };
        _ = paged.EffectiveOffset();
        return paged;
    }
    public QueryDefinition WithoutPagination() => this with { Page = null, PageSize = null, TakeKind = WindowTake.Result };
    /// <summary>The rows strictly after <paramref name="seek"/> in this definition's order; null reads from the start.</summary>
    public QueryDefinition After(WindowSeek? seek)
    {
        if (seek is not null && seek.Key.Count != Sort.Count)
            throw new ArgumentException("A seek holds one value for each term of the order it continues.", nameof(seek));
        return this with { Seek = seek };
    }
    /// <summary>A take that sizes one store call of a continuation rather than the caller's result.</summary>
    public QueryDefinition AsBatch() => this with { TakeKind = WindowTake.Batch };
    /// <summary>The definition without its window: no order, no seek, no take.</summary>
    public QueryDefinition WithoutWindow()
        => this with { Sort = Array.Empty<SortSpec>(), Seek = null, Page = null, PageSize = null, TakeKind = WindowTake.Result };

    /// <summary>
    /// The seek as a predicate over the order's members, for a store that spells its comparison through its own filter
    /// language, and for Koan when it judges the window itself. Null without a seek.
    /// </summary>
    public Filter? SeekFilter() => Seek is null ? null : WindowSeek.Predicate(Sort, Seek.Key, Seek.Nulls);
    public QueryDefinition ForPartition(string? partition) => this with { Partition = partition };
    public QueryDefinition WithCountStrategy(CountStrategy? strategy) => this with { CountStrategy = strategy };
}

/// <summary>Whether a take is the caller's result or one batch of a continuation (READ-WINDOW §3, rule 2).</summary>
public enum WindowTake
{
    /// <summary>The caller's window (a numbered page, <c>Top</c>, a keyset page of N+1): it follows every filter.</summary>
    Result = 0,
    /// <summary>One store call inside a continuation: it may precede Koan's filter, because the continuation advances
    /// from the last candidate the store returned and ends only on a short batch.</summary>
    Batch,
}

/// <summary>
/// The place a window continues after: one value for each term of its order, the identity last. A term whose member can
/// hold null carries null where the row it continues from holds none: that slot is the key's null-segment flag, and the
/// seek continues within the null block or past it by the judge's <see cref="Nulls"/> (owner decision O4).
/// </summary>
public sealed record WindowSeek(IReadOnlyList<object?> Key)
{
    /// <summary>
    /// Where the judge of the comparison places null: the store's declared placement when the store judges it, Koan's own
    /// (<see cref="NullPlacement.Low"/>) when Koan does. Stamped by the read that sends the seek; a seek that crosses a member
    /// which can hold null is never spelled without it.
    /// </summary>
    public NullPlacement Nulls { get; init; }

    /// <summary>
    /// Whether a term's member can hold null, so a seek across it needs a null segment: a value type that is not
    /// <see cref="Nullable{T}"/> at every step of the path holds a value on every row; anything else can be null.
    /// </summary>
    public static bool CanHoldNull(MemberPath path)
    {
        ArgumentNullException.ThrowIfNull(path);
        foreach (var member in path.Members)
        {
            var type = member switch
            {
                System.Reflection.PropertyInfo property => property.PropertyType,
                System.Reflection.FieldInfo field => field.FieldType,
                _ => typeof(object),
            };
            if (!type.IsValueType || Nullable.GetUnderlyingType(type) is not null) return true;
        }
        return !path.ValueType.IsValueType || Nullable.GetUnderlyingType(path.ValueType) is not null;
    }

    /// <summary>
    /// The rows strictly after <paramref name="key"/> in <paramref name="order"/>, in the form an index on the order
    /// answers as one range: a member no further than the key's and, at the key's own value, the rest of the order
    /// after the key's. The last term is the identity, which is never null. Every other term whose member can hold null
    /// has a null segment, placed by <paramref name="nulls"/> (mirrored by a descending term): with a null key the seek
    /// continues within the null block and then past it; with a value it continues past the value and then, where nulls
    /// follow values, into the null block.
    /// </summary>
    /// <exception cref="InvalidOperationException">A term other than the identity can hold null and
    /// <paramref name="nulls"/> is <see cref="NullPlacement.Undeclared"/>: no seek across it can be spelled.</exception>
    public static Filter Predicate(IReadOnlyList<SortSpec> order, IReadOnlyList<object?> key, NullPlacement nulls = NullPlacement.Undeclared)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(key);
        if (order.Count == 0 || key.Count != order.Count)
            throw new ArgumentException("A seek holds one value for each term of the order it continues.", nameof(key));
        if (key[^1] is null)
            throw new ArgumentException("A seek's last value is the identity, which is never null.", nameof(key));
        Filter? seek = null;
        for (var index = order.Count - 1; index >= 0; index--)
        {
            var term = order[index];
            var field = FieldPath.Of(term.Path.Members.Select(static member => member.Name).ToArray());
            var segmented = seek is not null && CanHoldNull(term.Path);
            if (key[index] is null && !segmented)
                throw new ArgumentException($"A seek holds null for '{term.Path.DotPath}', which cannot hold null.", nameof(key));
            if (segmented && nulls == NullPlacement.Undeclared)
                throw new InvalidOperationException(
                    $"A seek across '{term.Path.DotPath}', which can hold null, needs the judge's null placement; " +
                    "a store that declares none does not judge this order, and Koan judges it.");

            var value = FilterValue.Of(key[index]);
            var strict = Filtering.Filter.On(field, term.Desc ? FilterOperator.Lt : FilterOperator.Gt, value);
            if (seek is null)
            {
                seek = strict;
                continue;
            }
            var ranged = Filtering.Filter.All(
                Filtering.Filter.On(field, term.Desc ? FilterOperator.Lte : FilterOperator.Gte, value),
                Filtering.Filter.Any(strict, seek));
            if (!segmented)
            {
                seek = ranged;
                continue;
            }
            // The null block comes first in this term's direction where nulls are low ascending or high descending.
            var nullsFirst = (nulls == NullPlacement.Low) != term.Desc;
            var isNull = Filtering.Filter.On(field, FilterOperator.Eq, FilterValue.Of(null));
            var isSet = Filtering.Filter.On(field, FilterOperator.Ne, FilterValue.Of(null));
            seek = (key[index], nullsFirst) switch
            {
                // Within the null block (the rest of the order), then every value after it.
                (null, true) => Filtering.Filter.Any(isSet, Filtering.Filter.All(isNull, seek)),
                // Within the null block, which ends the order.
                (null, false) => Filtering.Filter.All(isNull, seek),
                // Past the value; the null block is behind it. A comparison never matches null.
                (_, true) => ranged,
                // Past the value, then the null block that follows every value.
                (_, false) => Filtering.Filter.Any(ranged, isNull),
            };
        }
        return seek!;
    }
}
