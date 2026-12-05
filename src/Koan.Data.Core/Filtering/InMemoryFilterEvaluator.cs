using System.Collections;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Koan.Data.Abstractions.Filtering;

/// <summary>
/// Executes a <see cref="Filter"/> against in-memory entities. This serves two roles:
/// the bounded in-memory fallback floor (for adapters that cannot push a node down) and
/// the convergence oracle (the reference result every adapter's native pushdown must match).
///
/// Implements the locked null/<c>Nin</c> semantics (DATA-XXXX §7): null/absent is not a
/// member of any set, so <see cref="FilterOperator.Nin"/> / <see cref="FilterOperator.HasNone"/>
/// match null/missing while <see cref="FilterOperator.In"/> / <see cref="FilterOperator.HasAny"/>
/// do not. Relational comparisons (<c>Gt/Gte/Lt/Lte</c>) are false when either side is null.
/// </summary>
public static class InMemoryFilterEvaluator
{
    /// <summary>Compile a complete row guard for an adapter that fences the observed document using native CAS.
    /// Equality is exact: a <see cref="DateTime"/> matches only the same value of the same kind — for a local time, the
    /// same side of an ambiguous daylight-saving hour — a <see cref="DateTimeOffset"/> only the same instant at the same
    /// offset, and a binary value only the same bytes, so a guard never matches a row it did not observe. Managed fields
    /// refuse: their values live in the persisted record, not in the entity the guard is evaluated over.</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static Func<T, bool> CompileConditional<T>(Filter filter)
    {
        Filter.RequireRowOnly(filter, "Conditional replacement");
        Demand(filter);
        var predicate = Build(filter, typeof(T), exact: true);
        return entity => entity is not null && predicate(entity);

        static void Demand(Filter guard)
        {
            switch (guard)
            {
                case AllOf all: foreach (var item in all.Operands) Demand(item); break;
                case AnyOf any: foreach (var item in any.Operands) Demand(item); break;
                case Not not: Demand(not.Operand); break;
                case FieldFilter field:
                    if (FieldPathResolver.Resolve(typeof(T), field.Field).IsManaged)
                        throw new NotSupportedException("Document CAS guards evaluated in memory do not support managed fields. Use an ordinary persisted revision field.");
                    break;
                default: throw new NotSupportedException("Conditional replacement requires a complete normalized row predicate.");
            }
        }
    }

    /// <summary>Compiles a filter into a reusable predicate over <typeparamref name="T"/> (fields resolved once).</summary>
    public static Func<T, bool> Compile<T>(Filter filter)
    {
        var predicate = Build(filter, typeof(T), exact: false);
        return entity => entity is not null && predicate(entity);
    }

    /// <summary>Convenience: filter an in-memory sequence.</summary>
    public static IEnumerable<T> Apply<T>(IEnumerable<T> source, Filter filter)
        => source.Where(Compile<T>(filter));

    /// <summary><paramref name="exact"/> compares a <see cref="DateTime"/> by its whole value and a
    /// <see cref="DateTimeOffset"/> by its instant and offset, as a conditional guard must; otherwise both by their instant
    /// alone, as queries always have.</summary>
    private static Func<object, bool> Build(Filter filter, Type rootType, bool exact)
    {
        switch (filter)
        {
            case AllOf all:
            {
                var ps = all.Operands.Select(o => Build(o, rootType, exact)).ToArray();
                return e => { foreach (var p in ps) if (!p(e)) return false; return true; };
            }
            case AnyOf any:
            {
                var ps = any.Operands.Select(o => Build(o, rootType, exact)).ToArray();
                return e => { foreach (var p in ps) if (p(e)) return true; return false; };
            }
            case Not n:
            {
                var inner = Build(n.Operand, rootType, exact);
                return e => !inner(e);
            }
            case ClrFilter clr:
            {
                var fn = clr.Predicate.Compile();
                return e => (bool)fn.DynamicInvoke(e)!;
            }
            case FieldFilter f:
                return BuildField(f, FieldPathResolver.Resolve(rootType, f.Field), exact);
            default:
                throw new NotSupportedException($"Unknown filter node '{filter.GetType().Name}'.");
        }
    }

    private static Func<object, bool> BuildField(FieldFilter f, ResolvedField field, bool exact)
    {
        var op = f.Operator;
        var ic = f.IgnoreCase;
        Func<object?, object?, bool, bool> eq = exact ? ExactEq : ValEq;

        if (op == FilterOperator.Exists)
        {
            var desired = ScalarRaw(f.Value) as bool? ?? true;
            return e => (UnwrapDynamic(field.GetValue(e)) is not null) == desired;
        }

        // A binary member is one value, not a collection of bytes: equality and set membership compare it by its bytes.
        var binary = field.LeafType == typeof(byte[]) && op is FilterOperator.Eq or FilterOperator.Ne or FilterOperator.In or FilterOperator.Nin;
        var comparable = binary ? typeof(byte[]) : field.ComparableType;
        var dynamicLeaf = comparable == typeof(object);

        if (field.TargetsCollection && !binary)
        {
            if (op == FilterOperator.Size)
            {
                var count = (int)FilterValueConverter.Convert(ScalarRaw(f.Value), typeof(int))!;
                return e => Count(UnwrapDynamic(field.GetValue(e)) as IEnumerable) == count;
            }

            var collMatcher = SetMatcher.Create(CoerceSet(f.Value, field.ComparableType), ic, exact, eq);
            var collSingle = CoerceScalar(f.Value, field.ComparableType);
            return e => EvaluateCollection(op, UnwrapDynamic(field.GetValue(e)) as IEnumerable, collMatcher, collSingle, ic, eq);
        }

        if (op is FilterOperator.In or FilterOperator.Nin)
        {
            var matcher = SetMatcher.Create(CoerceSet(f.Value, comparable), ic, exact, eq);
            // Nin matches null (null is not a member of any set) — locked semantics.
            return op == FilterOperator.In
                ? e => matcher.Contains(UnwrapDynamic(field.GetValue(e)))
                : e => !matcher.Contains(UnwrapDynamic(field.GetValue(e)));
        }

        var rhs = CoerceScalar(f.Value, comparable);
        var cmp = ic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return op switch
        {
            FilterOperator.Eq => e => eq(UnwrapDynamic(field.GetValue(e)), rhs, ic),
            FilterOperator.Ne => e => !eq(UnwrapDynamic(field.GetValue(e)), rhs, ic),
            FilterOperator.Gt or FilterOperator.Gte or FilterOperator.Lt or FilterOperator.Lte
                => e => CompareSatisfies(op, UnwrapDynamic(field.GetValue(e)), rhs, dynamicLeaf),
            FilterOperator.StartsWith => e => UnwrapDynamic(field.GetValue(e)) is string s && rhs is string p && s.StartsWith(p, cmp),
            FilterOperator.EndsWith => e => UnwrapDynamic(field.GetValue(e)) is string s && rhs is string p && s.EndsWith(p, cmp),
            FilterOperator.Contains => e => UnwrapDynamic(field.GetValue(e)) is string s && rhs is string p && s.Contains(p, cmp),
            _ => throw new NotSupportedException($"Operator '{op}' is not valid on scalar field '{field}'.")
        };
    }

    private static bool EvaluateCollection(FilterOperator op, IEnumerable? col, SetMatcher set, object? single, bool ic,
        Func<object?, object?, bool, bool> eq)
    {
        var items = Materialize(col);
        return op switch
        {
            FilterOperator.Has => items.Any(i => eq(i, single, ic)),
            FilterOperator.HasAny => items.Any(set.Contains),
            FilterOperator.HasAll => set.Raw.All(x => items.Any(i => eq(i, x, ic))),
            // null/empty collection is disjoint from any set -> HasNone matches (locked).
            FilterOperator.HasNone => !items.Any(set.Contains),
            // substring within a string element; null/missing/empty arrays match nothing, and a
            // non-string element never matches (the operator is declared on string collections only).
            FilterOperator.HasContains => items.Any(i => i is string s && single is string p && s.Contains(p, ic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)),
            _ => throw new NotSupportedException($"Operator '{op}' is not valid on a collection field.")
        };
    }

    // --- value helpers ---

    private static object? ScalarRaw(FilterValue v) => v switch
    {
        FilterValue.Scalar s => s.Value,
        FilterValue.Set st => st.Values.Count > 0 ? st.Values[0] : null,
        _ => null
    };

    private static IReadOnlyList<object?> SetRaw(FilterValue v) => v switch
    {
        FilterValue.Set st => st.Values,
        FilterValue.Scalar s => new[] { s.Value },
        _ => Array.Empty<object?>()
    };

    private static object? CoerceScalar(FilterValue v, Type t) => FilterValueConverter.Convert(ScalarRaw(v), t);

    private static List<object?> CoerceSet(FilterValue v, Type t)
        => SetRaw(v).Select(x => FilterValueConverter.Convert(x, t)).ToList();

    /// <summary>Value equality; a binary value compares by its bytes.</summary>
    private static bool ValEq(object? a, object? b, bool ic)
    {
        if (ic && a is string sa && b is string sb) return string.Equals(sa, sb, StringComparison.OrdinalIgnoreCase);
        if (a is byte[] ba && b is byte[] bb) return ba.AsSpan().SequenceEqual(bb);
        if (a is null || b is null) return a is null && b is null;
        if (a.GetType() != b.GetType() && TryCompareNumbers(a, b, out var numCmp)) return numCmp == 0;
        return a.Equals(b);
    }

    /// <summary>The equality a conditional guard demands: <see cref="ValEq"/>, except that a <see cref="DateTime"/> matches
    /// only the same whole value — ticks, kind and, for a local time, which side of an ambiguous daylight-saving hour it
    /// names — and a <see cref="DateTimeOffset"/> only the same instant at the same offset. A guard must never match a row
    /// it did not observe.</summary>
    private static bool ExactEq(object? a, object? b, bool ic) => (a, b) switch
    {
        (DateTime da, DateTime db) => Bits(da) == Bits(db),
        (DateTimeOffset oa, DateTimeOffset ob) => oa.UtcTicks == ob.UtcTicks && oa.Offset == ob.Offset,
        _ => ValEq(a, b, ic),
    };

    /// <summary>A <see cref="DateTime"/>'s whole stored value: ticks, kind, and the bit that tells the two local times of an
    /// ambiguous daylight-saving hour apart.</summary>
    private static ulong Bits(DateTime value) => Unsafe.As<DateTime, ulong>(ref value);

    /// <summary>
    /// Compiled set-membership matcher that preserves <see cref="ValEq"/> / <see cref="ExactEq"/> semantics
    /// while indexing large uniform sets for O(1) lookups instead of scanning linearly per row.
    /// </summary>
    private sealed class SetMatcher
    {
        private readonly List<object?> _raw;
        private readonly bool _ic;
        private readonly Func<object?, object?, bool, bool> _eq;
        private readonly bool _hasNull;
        private readonly HashSet<string>? _strings;
        private readonly HashSet<ulong>? _dateBits;
        private readonly HashSet<(long UtcTicks, TimeSpan Offset)>? _exactOffsets;
        private readonly HashSet<object>? _objects;
        private readonly Type? _exactType;
        private readonly bool _numericFallback;

        private SetMatcher(
            List<object?> raw,
            bool ic,
            Func<object?, object?, bool, bool> eq,
            bool hasNull = false,
            HashSet<string>? strings = null,
            HashSet<ulong>? dateBits = null,
            HashSet<(long UtcTicks, TimeSpan Offset)>? exactOffsets = null,
            HashSet<object>? objects = null,
            Type? exactType = null,
            bool numericFallback = false)
        {
            _raw = raw;
            _ic = ic;
            _eq = eq;
            _hasNull = hasNull;
            _strings = strings;
            _dateBits = dateBits;
            _exactOffsets = exactOffsets;
            _objects = objects;
            _exactType = exactType;
            _numericFallback = numericFallback;
        }

        public IReadOnlyList<object?> Raw => _raw;

        public static SetMatcher Create(List<object?> raw, bool ic, bool exact, Func<object?, object?, bool, bool> eq)
        {
            if (raw.Count <= 8) return new SetMatcher(raw, ic, eq);

            var hasNull = false;
            Type? elementType = null;
            var uniform = true;
            foreach (var item in raw)
            {
                if (item is null) { hasNull = true; continue; }
                var type = item.GetType();
                if (elementType is null) elementType = type;
                else if (elementType != type) { uniform = false; break; }
            }

            if (!uniform || elementType is null || elementType == typeof(byte[]))
                return new SetMatcher(raw, ic, eq);

            if (elementType == typeof(string))
            {
                var set = new HashSet<string>(raw.Count, ic ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
                foreach (var item in raw) if (item is string s) set.Add(s);
                return new SetMatcher(raw, ic, eq, hasNull: hasNull, strings: set);
            }

            if (exact && elementType == typeof(DateTime))
            {
                var set = new HashSet<ulong>(raw.Count);
                foreach (var item in raw) if (item is DateTime dt) set.Add(Bits(dt));
                return new SetMatcher(raw, ic, eq, hasNull: hasNull, dateBits: set);
            }

            if (exact && elementType == typeof(DateTimeOffset))
            {
                var set = new HashSet<(long, TimeSpan)>(raw.Count);
                foreach (var item in raw) if (item is DateTimeOffset dto) set.Add((dto.UtcTicks, dto.Offset));
                return new SetMatcher(raw, ic, eq, hasNull: hasNull, exactOffsets: set);
            }

            var objects = new HashSet<object>(raw.Count);
            foreach (var item in raw) if (item is not null) objects.Add(item);
            var isNumeric = raw.Any(static item => item is not null && IsNumeric(item));
            return new SetMatcher(raw, ic, eq, hasNull: hasNull, objects: objects, exactType: elementType, numericFallback: isNumeric);
        }

        public bool Contains(object? value)
        {
            if (_strings is not null)
                return value is null ? _hasNull : value is string s && _strings.Contains(s);
            if (_dateBits is not null)
                return value is null ? _hasNull : value is DateTime dt && _dateBits.Contains(Bits(dt));
            if (_exactOffsets is not null)
                return value is null ? _hasNull : value is DateTimeOffset dto && _exactOffsets.Contains((dto.UtcTicks, dto.Offset));
            if (_objects is not null)
            {
                if (value is null) return _hasNull;
                if (value.GetType() == _exactType) return _objects.Contains(value);
                return _numericFallback && IsNumeric(value) && LinearContains(value);
            }

            return LinearContains(value);
        }

        private bool LinearContains(object? value)
        {
            foreach (var x in _raw) if (_eq(value, x, _ic)) return true;
            return false;
        }
    }

    private static bool CompareSatisfies(FilterOperator op, object? a, object? b, bool allowDynamicMismatch)
    {
        if (a is null || b is null) return false; // SQL-like: comparisons with null are false
        int c;
        if (a is string sa && b is string sb)
        {
            c = string.CompareOrdinal(sa, sb);
        }
        else if (a.GetType() != b.GetType())
        {
            if (TryCompareNumbers(a, b, out var numCmp))
                c = numCmp;
            else if (allowDynamicMismatch)
                return false;
            else
                c = Comparer.Default.Compare(a, b);
        }
        else
        {
            c = Comparer.Default.Compare(a, b);
        }
        return op switch
        {
            FilterOperator.Gt => c > 0,
            FilterOperator.Gte => c >= 0,
            FilterOperator.Lt => c < 0,
            FilterOperator.Lte => c <= 0,
            _ => false
        };
    }

    private static object? UnwrapDynamic(object? value) => value switch
    {
        JsonElement element => UnwrapJsonElement(element),
        JsonValue jsonValue => UnwrapJsonValue(jsonValue),
        _ => value
    };

    private static object? UnwrapJsonValue(JsonValue jsonValue) =>
        jsonValue.TryGetValue<JsonElement>(out var element)
            ? UnwrapJsonElement(element)
            : jsonValue.GetValue<object?>();

    private static object? UnwrapJsonElement(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.TryGetInt64(out var l) ? l : element.GetDouble(),
        JsonValueKind.Array => element.EnumerateArray().Select(UnwrapJsonElement).ToList(),
        _ => element
    };

    private static bool IsNumeric(object value) =>
        value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal;

    private static bool TryCompareNumbers(object a, object b, out int result)
    {
        result = 0;
        if (!IsNumeric(a) || !IsNumeric(b)) return false;
        if (a is float or double || b is float or double)
        {
            var da = Convert.ToDouble(a, CultureInfo.InvariantCulture);
            var db = Convert.ToDouble(b, CultureInfo.InvariantCulture);
            result = da.CompareTo(db);
            return true;
        }
        var decA = Convert.ToDecimal(a, CultureInfo.InvariantCulture);
        var decB = Convert.ToDecimal(b, CultureInfo.InvariantCulture);
        result = decA.CompareTo(decB);
        return true;
    }

    private static List<object?> Materialize(IEnumerable? col)
    {
        var list = new List<object?>();
        if (col is not null) foreach (var x in col) list.Add(x);
        return list;
    }

    private static int Count(IEnumerable? col)
    {
        if (col is null) return 0;
        if (col is ICollection c) return c.Count;
        var n = 0;
        foreach (var _ in col) n++;
        return n;
    }
}
