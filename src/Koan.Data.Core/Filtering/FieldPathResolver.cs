using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions.Pipeline;

namespace Koan.Data.Abstractions.Filtering;

/// <summary>
/// Resolves a <see cref="FieldPath"/> into a <see cref="ResolvedField"/> against an entity
/// type: exact-case member binding with an unambiguous case-insensitive fallback, nested dot-paths,
/// and leaf collection detection.
/// Strict — an unresolvable segment throws <see cref="InvalidFilterFieldException"/>.
///
/// Harvested from the sort path's <c>MemberPathResolver</c>; the two converge onto this in a
/// later phase so filter and sort share one field-binding contract.
/// </summary>
public static class FieldPathResolver
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public;

    // Resolution is a pure function of (rootType, path) and reflection-bound, so it is memoized: every
    // pushed filter AND sort spec resolves its field on the (hot) per-query translation path, and the
    // reflective member walk is otherwise repeated for the same handful of (type, path) pairs forever.
    // FieldPath itself is not value-equal (its Segments list compares by reference), so the key is the
    // joined path string — allocation-free for the common single-segment case. Only successful resolutions
    // are cached; an unresolvable path keeps throwing (the strict contract callers depend on).
    private const int PathsPerType = 256;
    private static readonly ConditionalWeakTable<Type, TypePathCache> Cache = new();

    public static ResolvedField Resolve(Type rootType, FieldPath path)
    {
        if (rootType is null) throw new ArgumentNullException(nameof(rootType));
        if (path is null || path.Segments.Count == 0)
            throw new InvalidFilterFieldException(path?.ToString() ?? string.Empty, rootType!, string.Empty, "Field path is empty.");

        var key = (
            path.Segments.Count == 1 ? path.Segments[0] : string.Join('.', path.Segments),
            path.ManagedClrType);

        if (path.ManagedClrType is null && path.Segments.Count == 1 && !ManagedFieldRegistry.IsEmpty)
        {
            var storageName = path.Segments[0];
            var managed = ManagedFieldRegistry.ForType(rootType)
                .FirstOrDefault(descriptor => string.Equals(descriptor.StorageName, storageName, StringComparison.Ordinal));
            if (managed is not null)
            {
                var comparable = Nullable.GetUnderlyingType(managed.ClrType) ?? managed.ClrType;
                return new ResolvedField(rootType, [], managed.ClrType, comparable,
                    TargetsCollection: false, ElementType: null, IsManaged: true, StorageName: managed.StorageName,
                    CanonicalPath: FieldPath.Managed(managed.StorageName, managed.ClrType));
            }
        }

        return Cache.GetValue(rootType, static _ => new TypePathCache()).GetOrAdd(
            key,
            () => ResolveCore(rootType, path));
    }

    private static ResolvedField ResolveCore(Type rootType, FieldPath path)
    {
        if (path.ManagedClrType is { } declaredManagedType && path.Segments.Count == 1)
        {
            var storageName = path.Segments[0];
            var managedComparable = Nullable.GetUnderlyingType(declaredManagedType) ?? declaredManagedType;
            return new ResolvedField(
                rootType,
                Array.Empty<MemberInfo>(),
                declaredManagedType,
                managedComparable,
                TargetsCollection: false,
                ElementType: null,
                IsManaged: true,
                StorageName: storageName,
                CanonicalPath: FieldPath.Managed(storageName, declaredManagedType));
        }

        var members = new List<MemberInfo>(path.Segments.Count);
        var canonicalSegments = new string[path.Segments.Count];
        var dynamicSegments = new bool[path.Segments.Count];
        var steps = new SegmentStep[path.Segments.Count];
        var hasDynamic = false;
        var inDynamicContext = false;
        var currentType = rootType;

        for (var i = 0; i < path.Segments.Count; i++)
        {
            var segment = path.Segments[i];

            if (i > 0 && TryGetDictionaryValueType(currentType, out var dictValueType, out var tryGetValue))
            {
                hasDynamic = true;
                inDynamicContext = true;
                dynamicSegments[i] = true;
                canonicalSegments[i] = segment;
                steps[i] = SegmentStep.Dynamic(segment, tryGetValue, null);
                currentType = dictValueType;
                continue;
            }

            if (i > 0 && inDynamicContext && IsUntypedDynamic(currentType))
            {
                hasDynamic = true;
                dynamicSegments[i] = true;
                canonicalSegments[i] = segment;
                steps[i] = SegmentStep.Dynamic(segment, null, null);
                currentType = typeof(object);
                continue;
            }

            // Mid-path collection: dive into the element type before resolving the next segment.
            var elementType = TryGetElementType(currentType);
            if (elementType is not null && i > 0) currentType = elementType;

            if (i > 0 && IsScalarValueType(currentType))
                throw new InvalidFilterFieldException(path.ToString(), rootType, segment,
                    $"Scalar type '{currentType.Name}' has no queryable nested field '{segment}'.");

            var prop = FindProperty(currentType, segment, path, rootType);
            if (prop is null && elementType is not null)
            {
                prop = FindProperty(elementType, segment, path, rootType);
                if (prop is not null) currentType = elementType;
            }
            if (prop is null && i > 0 && TryGetStringIndexer(currentType, out var indexer))
            {
                hasDynamic = true;
                inDynamicContext = true;
                dynamicSegments[i] = true;
                canonicalSegments[i] = segment;
                steps[i] = SegmentStep.Dynamic(segment, null, indexer.GetMethod);
                currentType = indexer.PropertyType;
                continue;
            }
            if (prop is null)
                throw new InvalidFilterFieldException(path.ToString(), rootType, segment);
            if (prop.IsDefined(typeof(Koan.Data.Abstractions.Annotations.ClassifiedAttribute), inherit: true))
                throw new NotSupportedException(
                    $"Property '{rootType.Name}.{prop.Name}' is marked [Classified] and is encrypted with a randomized nonce at rest; filtering on classified fields is not supported.");

            members.Add(prop);
            canonicalSegments[i] = prop.Name;
            dynamicSegments[i] = false;
            steps[i] = SegmentStep.FromProperty(prop);
            currentType = prop.PropertyType;
            inDynamicContext = false;
        }

        var leafType = currentType;
        var element = TryGetElementType(leafType);
        var targetsCollection = element is not null;
        var comparable = targetsCollection
            ? element!
            : Nullable.GetUnderlyingType(leafType) ?? leafType;

        return new ResolvedField(rootType, members.ToArray(), leafType, comparable, targetsCollection, element,
            CanonicalPath: FieldPath.Of(canonicalSegments))
        {
            DynamicSegments = hasDynamic ? Array.AsReadOnly(dynamicSegments) : null,
            ValueReader = hasDynamic ? BuildReader(steps) : null
        };
    }

    private static PropertyInfo? FindProperty(Type type, string segment, FieldPath path, Type rootType)
    {
        var properties = type.GetProperties(Flags).Where(static p => p.GetIndexParameters().Length == 0).ToArray();
        var exact = properties.Where(property =>
            string.Equals(property.Name, segment, StringComparison.Ordinal)).ToArray();
        if (exact.Length == 1) return exact[0];
        if (exact.Length > 1)
            throw new InvalidFilterFieldException(path.ToString(), rootType, segment,
                "The exact member name is ambiguous on the CLR type.");

        var insensitive = properties.Where(property =>
            string.Equals(property.Name, segment, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (insensitive.Length == 1) return insensitive[0];
        if (insensitive.Length > 1)
            throw new InvalidFilterFieldException(path.ToString(), rootType, segment,
                "Use the member's exact casing because this type declares multiple case-insensitive matches.");
        return null;
    }

    internal static bool IsStringDictionaryType(Type type)
        => TryGetDictionaryValueType(type, out _, out _) || TryGetStringIndexer(type, out _);

    private static bool IsScalarValueType(Type type)
    {
        var effective = Nullable.GetUnderlyingType(type) ?? type;
        return effective.IsPrimitive || effective.IsEnum || effective == typeof(string) || effective == typeof(decimal) ||
               effective == typeof(Guid) || effective == typeof(DateTime) || effective == typeof(DateTimeOffset) ||
               effective == typeof(DateOnly) || effective == typeof(TimeOnly) || effective == typeof(TimeSpan) ||
               effective == typeof(byte[]);
    }

    private static bool TryGetDictionaryValueType(Type type, out Type valueType, out MethodInfo? tryGetValue)
    {
        var effective = Nullable.GetUnderlyingType(type) ?? type;
        if (TryMatchDictionaryInterface(effective, out valueType, out tryGetValue))
            return true;

        foreach (var iface in effective.GetInterfaces())
        {
            if (TryMatchDictionaryInterface(iface, out valueType, out tryGetValue))
                return true;
        }

        if (typeof(IDictionary).IsAssignableFrom(effective))
        {
            valueType = typeof(object);
            tryGetValue = null;
            return true;
        }

        if (effective == typeof(JsonObject) || effective == typeof(JsonNode) ||
            effective == typeof(JsonElement) || effective == typeof(DataObject))
        {
            valueType = typeof(object);
            tryGetValue = null;
            return true;
        }

        valueType = null!;
        tryGetValue = null;
        return false;
    }

    private static bool TryMatchDictionaryInterface(Type candidate, out Type valueType, out MethodInfo? tryGetValue)
    {
        if (candidate.IsGenericType)
        {
            var definition = candidate.GetGenericTypeDefinition();
            if ((definition == typeof(IDictionary<,>) || definition == typeof(IReadOnlyDictionary<,>)) &&
                candidate.GetGenericArguments() is [var keyType, var valType] &&
                keyType == typeof(string))
            {
                valueType = valType;
                tryGetValue = candidate.GetMethod("TryGetValue", BindingFlags.Instance | BindingFlags.Public);
                return true;
            }
        }

        valueType = null!;
        tryGetValue = null;
        return false;
    }

    private static bool TryGetStringIndexer(Type type, out PropertyInfo indexer)
    {
        var effective = Nullable.GetUnderlyingType(type) ?? type;
        foreach (var prop in effective.GetProperties(Flags))
        {
            if (prop.GetMethod is not null &&
                prop.GetIndexParameters() is [var parameter] &&
                parameter.ParameterType == typeof(string))
            {
                indexer = prop;
                return true;
            }
        }

        indexer = null!;
        return false;
    }

    private static bool IsUntypedDynamic(Type type)
        => type == typeof(object) || type == typeof(JsonElement) || type == typeof(JsonNode) ||
           type == typeof(JsonObject) || type == typeof(DataObject);

    private static Func<object?, object?> BuildReader(SegmentStep[] steps) => entity =>
    {
        var current = entity;
        foreach (var step in steps)
        {
            if (current is null) return null;
            current = step.Read(current);
        }
        return current;
    };

    private readonly record struct SegmentStep(
        PropertyInfo? Property,
        string? Key,
        MethodInfo? TryGetValue,
        MethodInfo? IndexerGet)
    {
        public static SegmentStep FromProperty(PropertyInfo property) => new(property, null, null, null);
        public static SegmentStep Dynamic(string key, MethodInfo? tryGetValue, MethodInfo? indexerGet) => new(null, key, tryGetValue, indexerGet);

        public object? Read(object current)
        {
            if (Property is not null) return Property.GetValue(current);
            return ReadDynamicSegment(current, Key!, TryGetValue, IndexerGet);
        }

        private static object? ReadDynamicSegment(object current, string key, MethodInfo? tryGetValue, MethodInfo? indexerGet)
        {
            if (current is IDictionary dict)
                return dict.Contains(key) ? dict[key] : null;
            if (current is JsonObject jsonObj)
                return jsonObj.TryGetPropertyValue(key, out var node) ? node : null;
            if (current is JsonElement jsonEl)
                return jsonEl.ValueKind == JsonValueKind.Object && jsonEl.TryGetProperty(key, out var propEl) ? propEl : null;
            if (current is DataObject dataObj)
            {
                foreach (var prop in dataObj.Properties)
                    if (string.Equals(prop.Name, key, StringComparison.Ordinal)) return prop.Value;
                foreach (var prop in dataObj.Properties)
                    if (string.Equals(prop.Name, key, StringComparison.OrdinalIgnoreCase)) return prop.Value;
                return null;
            }
            if (tryGetValue is not null)
            {
                var args = new object?[] { key, null };
                return tryGetValue.Invoke(current, args) is true ? args[1] : null;
            }
            if (indexerGet is not null)
            {
                try { return indexerGet.Invoke(current, [key]); }
                catch (TargetInvocationException ex) when (ex.InnerException is KeyNotFoundException) { return null; }
            }

            var runtimeType = current.GetType();
            if (TryGetDictionaryValueType(runtimeType, out _, out var runtimeTryGet) && runtimeTryGet is not null)
            {
                var args = new object?[] { key, null };
                return runtimeTryGet.Invoke(current, args) is true ? args[1] : null;
            }
            var runtimeProp = runtimeType.GetProperty(key, Flags) ?? runtimeType.GetProperty(key, Flags | BindingFlags.IgnoreCase);
            return runtimeProp?.GetMethod is not null && runtimeProp.GetIndexParameters().Length == 0
                ? runtimeProp.GetValue(current)
                : null;
        }
    }

    /// <summary>Element type when <paramref name="t"/> is a generic enumerable (excluding string), else null.</summary>
    public static Type? TryGetElementType(Type t)
    {
        if (t == typeof(string)) return null;
        if (t.IsArray) return t.GetElementType();

        foreach (var iface in t.GetInterfaces())
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                return iface.GetGenericArguments()[0];

        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            return t.GetGenericArguments()[0];

        if (typeof(IEnumerable).IsAssignableFrom(t) && t != typeof(string))
            return typeof(object);

        return null;
    }

    private sealed class TypePathCache
    {
        private readonly object _gate = new();
        private readonly Dictionary<(string Path, Type? Managed), ResolvedField> _fields = new();

        public ResolvedField GetOrAdd(
            (string Path, Type? Managed) key,
            Func<ResolvedField> create)
        {
            lock (_gate)
            {
                if (_fields.TryGetValue(key, out var existing)) return existing;
                var created = create();
                if (_fields.Count < PathsPerType) _fields.Add(key, created);
                return created;
            }
        }
    }
}
