using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Core.Filtering;

namespace Koan.Data.Core.Querying;

/// <summary>
/// What a store needs to declare and spell the read window (READ-WINDOW §3) through its own filter language: whether that
/// language compares a seek over an order's members, and the predicate a seek becomes when the store spells it there.
/// </summary>
public static class StoreWindow
{
    /// <summary>
    /// Whether a store whose filter language is <paramref name="support"/> compares a seek over <paramref name="order"/>'s
    /// members. An order that holds a collection or aggregate term never carries a seek (a keyset names one value per
    /// member), so only its order needs judging.
    /// </summary>
    public static bool Compares(IReadOnlyList<SortSpec> order, FilterSupport support, Type entityType)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(support);
        if (order.Count == 0) return true;
        if (order.Any(static term => term.Path.TraversesCollection || term.Aggregation != SortAggregation.None)) return true;
        // The probe holds a value of each member's type, so a store that compares only numbers judges a numeric order (RW3).
        // A member that can hold null is also probed at its null segment, both ways (null key, and a value followed by the
        // null block), so a store that cannot spell "is null" and "is set" does not judge an order a seek crosses it in (O4).
        var values = order.Select(static term => Probe(term.Path.ValueType)).ToArray();
        // A member that cannot hold null and whose type has no probe value is not proven comparable: Koan judges it.
        for (var index = 0; index < order.Count; index++)
            if (values[index] is null && (index == order.Count - 1 || !WindowSeek.CanHoldNull(order[index].Path))) return false;
        if (!Spells(WindowSeek.Predicate(order, values, NullPlacement.High), support, entityType)) return false;
        if (order.Count < 2 || !order.Take(order.Count - 1).Any(static term => WindowSeek.CanHoldNull(term.Path))) return true;
        var nulls = order.Select((term, index) => index < order.Count - 1 && WindowSeek.CanHoldNull(term.Path) ? null : values[index]).ToArray();
        return Spells(WindowSeek.Predicate(order, nulls, NullPlacement.Low), support, entityType);
    }

    private static bool Spells(Filter probe, FilterSupport support, Type entityType)
        => FilterSplitter.Split(probe, support, entityType).Residual is null;

    // A value of the member's type for the comparison probe, or null where none is known without constructing one.
    private static object? Probe(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(string)) return string.Empty;
        if (type.IsEnum) return Enum.ToObject(type, 0);
        if ((type.IsPrimitive && type != typeof(IntPtr) && type != typeof(UIntPtr)) || type == typeof(decimal)) return Convert.ChangeType(0, type, System.Globalization.CultureInfo.InvariantCulture);
        if (type == typeof(Guid)) return Guid.Empty;
        if (type == typeof(DateTime)) return DateTime.UnixEpoch;
        if (type == typeof(DateTimeOffset)) return DateTimeOffset.UnixEpoch;
        if (type == typeof(DateOnly)) return DateOnly.MinValue;
        if (type == typeof(TimeOnly)) return TimeOnly.MinValue;
        if (type == typeof(TimeSpan)) return TimeSpan.Zero;
        return null;
    }

    /// <summary>The definition's filter with its seek, for a store that spells the seek through its filter language.</summary>
    public static Filter? FilterWithSeek(QueryDefinition query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Filter.And(query.Filter, query.SeekFilter());
    }
}
