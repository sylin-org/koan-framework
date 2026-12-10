using System.Collections;
using System.ComponentModel.DataAnnotations.Schema;
using System.Reflection;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.AI.Attributes;
using Koan.Data.Core.Model;

namespace Koan.Data.AI;

/// <summary>
/// Extracts an entity's <b>filterable facets</b> as vector metadata keyed by CLR property name
/// (AI-0036 §9 D1). Stamping these at embed-write time is what makes the lambda filter DX sound by
/// construction: <c>Chain.Retrieve&lt;Doc&gt;(q, filter: d =&gt; d.Year &gt; 2020)</c> lowers to a metadata
/// key <c>"Year"</c> that this method guarantees exists on the stored vector.
/// </summary>
/// <remarks>
/// Zero-setup, sane defaults: every short scalar/string/enum/date/guid property and string
/// collection is stamped automatically — no attributes required. Excluded by default: <c>Id</c> (the
/// vector key), anything marked <c>[EmbeddingIgnore]</c>, complex/nested objects, and <b>long
/// strings</b> (over <see cref="MaxFacetLength"/> chars — those are content, not facets, and stamping
/// them would bloat every vector record). A future <c>[VectorFilterIgnore]</c> can refine this.
/// </remarks>
public static class VectorFilterableMetadata
{
    /// <summary>Strings longer than this are treated as content (not a filterable facet) and skipped.</summary>
    public const int MaxFacetLength = 512;

    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase) { "Id" };

    public static IReadOnlyDictionary<string, object>? Extract(object? entity)
    {
        if (entity is null) return null;

        Dictionary<string, object>? bag = null;
        var entityType = entity.GetType();
        foreach (var prop in entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!prop.CanRead || prop.GetIndexParameters().Length > 0) continue;
            if (Excluded.Contains(prop.Name)) continue;
            if (LeftOut(prop) || !MayIndex(entityType, prop)) continue;

            object? value;
            try { value = prop.GetValue(entity); }
            catch { continue; }
            if (value is null) continue;

            if (!TryFacet(value, out var facet)) continue;

            (bag ??= new Dictionary<string, object>())[prop.Name] = facet!;
        }

        return bag;
    }

    /// <summary>
    /// Whether <paramref name="property"/>'s value may leave to an index (vector metadata or search text): the Entity
    /// member's folded policy when <paramref name="ownerType"/> is an Entity, else the property's own (SEC-0045).
    /// </summary>
    internal static bool MayIndex(Type ownerType, PropertyInfo property)
        => (EntityDescriptor.TryFor(ownerType, out var descriptor) && descriptor.Member(property.Name) is { } member
                ? member.Policy
                : FieldPolicy.Resolve(property))
            .MayLeave(Egress.Index);

    // [EmbeddingIgnore], [IgnoreStorage] or [NotMapped], on the property or any property it overrides (SEC-0047).
    private static bool LeftOut(PropertyInfo property)
        => MemberFacts.Of(property) is { IsIgnored: true } or { IsEmbeddingIgnored: true };

    private static bool TryFacet(object value, out object? facet)
    {
        facet = null;
        switch (value)
        {
            case string s:
                if (s.Length > MaxFacetLength) return false;
                facet = s; return true;
            case bool or sbyte or byte or short or ushort or int or uint or long or ulong
                or float or double or decimal:
                facet = value; return true;
            case Enum e:
                facet = e.ToString(); return true;
            case DateTime or DateTimeOffset or DateOnly or TimeOnly or Guid:
                facet = value; return true;
            case IEnumerable<string> strings:
                var list = strings.Where(x => x is not null && x.Length <= MaxFacetLength).ToArray();
                if (list.Length == 0) return false;
                facet = list; return true;
            case IEnumerable enumerable: // arrays/lists of scalars or enums (string handled above)
                var items = new List<object>();
                foreach (var item in enumerable)
                {
                    if (item is null) continue;
                    // each element must itself be a scalar/string facet, not a nested collection
                    if (item is not string && item is IEnumerable) return false;
                    if (!TryFacet(item, out var f) || f is null) return false;
                    items.Add(f);
                }
                if (items.Count == 0) return false;
                facet = items.ToArray(); return true;
            default:
                return false; // complex/nested object -> not a filterable facet
        }
    }

    internal static FilterSplit SplitForVector(Filter filter, FilterSupport caps, Type entityType)
    {
        var split = FilterSplitter.Split(filter, caps);
        if (split.Pushable is null)
            return split;

        var safe = PartitionVectorMetadataFilter(split.Pushable, entityType);
        return safe.Residual is null
            ? split
            : new FilterSplit(safe.Pushable, Filter.And(safe.Residual, split.Residual));
    }

    /// <summary>
    /// The in-memory judgement of a split over hydrated rows. Vector facets are stamped at write time and can lag the
    /// row, so a pushed filter only selects candidates: the pushed part and any row-only residual are evaluated again
    /// against the loaded entity. A residual that needs a provider-bound counterpart is left to the store read.
    /// </summary>
    internal static Func<TEntity, bool>? HydratedCheck<TEntity>(FilterSplit split)
    {
        var residual = split.Residual is { } r && !Filter.HasCounterpart(r) ? r : null;
        var judged = Filter.And(split.Pushable, residual);
        return judged is null ? null : InMemoryFilterEvaluator.Compile<TEntity>(judged);
    }

    private static FilterSplit PartitionVectorMetadataFilter(Filter filter, Type entityType)
    {
        switch (filter)
        {
            case AllOf all:
            {
                var push = new List<Filter>();
                var res = new List<Filter>();
                foreach (var child in all.Operands)
                {
                    var s = PartitionVectorMetadataFilter(child, entityType);
                    if (s.Pushable is not null) push.Add(s.Pushable);
                    if (s.Residual is not null) res.Add(s.Residual);
                }
                return new FilterSplit(
                    push.Count == 0 ? null : (push.Count == 1 ? push[0] : new AllOf(push)),
                    res.Count == 0 ? null : (res.Count == 1 ? res[0] : new AllOf(res)));
            }
            case AnyOf any:
            {
                var allPushable = any.Operands.All(child => PartitionVectorMetadataFilter(child, entityType).Residual is null);
                return allPushable ? new FilterSplit(filter, null) : new FilterSplit(null, filter);
            }
            case Not not:
            {
                var inner = PartitionVectorMetadataFilter(not.Operand, entityType);
                return inner.Residual is null ? new FilterSplit(filter, null) : new FilterSplit(null, filter);
            }
            case FieldFilter ff:
                return IsVectorMetadataFacet(entityType, ff.Field)
                    ? new FilterSplit(filter, null)
                    : new FilterSplit(null, filter);
            default:
                return new FilterSplit(null, filter);
        }
    }

    internal static bool IsVectorMetadataFacet(Type entityType, FieldPath path)
    {
        if (path.Segments.Count != 1) return false;
        var name = path.Segments[0];
        if (Excluded.Contains(name)) return false;

        var prop = entityType.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        if (prop is null || !prop.CanRead || prop.GetIndexParameters().Length > 0) return false;

        if (LeftOut(prop) || !MayIndex(entityType, prop))
            return false;

        return IsFacetablePropertyType(prop.PropertyType);
    }

    private static bool IsFacetablePropertyType(Type type)
    {
        if (IsFacetableScalar(type)) return true;
        if (type == typeof(string)) return true;
        if (type.IsArray)
            return IsFacetableScalar(type.GetElementType()!);
        foreach (var iface in type.GetInterfaces())
        {
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                return IsFacetableScalar(iface.GetGenericArguments()[0]);
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            return IsFacetableScalar(type.GetGenericArguments()[0]);
        return false;
    }

    private static bool IsFacetableScalar(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        return t == typeof(string)
            || t == typeof(bool) || t == typeof(sbyte) || t == typeof(byte)
            || t == typeof(short) || t == typeof(ushort) || t == typeof(int) || t == typeof(uint)
            || t == typeof(long) || t == typeof(ulong) || t == typeof(float)
            || t == typeof(double) || t == typeof(decimal)
            || t.IsEnum
            || t == typeof(DateTime) || t == typeof(DateTimeOffset)
            || t == typeof(DateOnly) || t == typeof(TimeOnly) || t == typeof(Guid);
    }
}
