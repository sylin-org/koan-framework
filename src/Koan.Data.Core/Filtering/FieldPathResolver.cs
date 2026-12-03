using System.Collections;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core.Model;

namespace Koan.Data.Abstractions.Filtering;

/// <summary>
/// Resolves a <see cref="FieldPath"/> into a <see cref="ResolvedField"/> against an entity
/// type: exact-case member binding with an unambiguous case-insensitive fallback, nested dot-paths,
/// and leaf collection detection.
/// Strict — an unresolvable segment throws <see cref="InvalidFilterFieldException"/>.
///
/// The one field-binding contract: the sort path's <c>MemberPathResolver</c> resolves through it too. A segment on an
/// Entity reads the descriptor's member table; only a nested type that is not an Entity is reflected, once per path.
/// </summary>
public static class FieldPathResolver
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public;

    public static ResolvedField Resolve(Type rootType, FieldPath path)
    {
        if (rootType is null) throw new ArgumentNullException(nameof(rootType));
        if (path is null || path.Segments.Count == 0)
            throw new InvalidFilterFieldException(path?.ToString() ?? string.Empty, rootType!, string.Empty, "Field path is empty.");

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

        var field = Members(rootType, path);
        if (field.ClassifiedMember is { } classified)
            throw new NotSupportedException(
                $"Property '{rootType.Name}.{classified}' is marked [Classified] and is encrypted with a randomized nonce at rest; filtering on classified fields is not supported.");
        return field;
    }

    /// <summary>
    /// The member chain of <paramref name="path"/>, without the managed-field lookup or the classified refusal (the sort
    /// path applies its own). Resolution is a pure function of (root, path): an Entity root memoizes it on its descriptor
    /// (<see cref="EntityDescriptor.Paths"/>); a failure is not kept, so an unresolvable path keeps throwing.
    /// </summary>
    internal static ResolvedField Members(Type rootType, FieldPath path)
    {
        if (!EntityDescriptor.TryFor(rootType, out var descriptor)) return ResolveCore(rootType, path);
        // FieldPath is not value-equal (its Segments compare by reference), so the key is the joined path string.
        var key = (path.Segments.Count == 1 ? path.Segments[0] : string.Join('.', path.Segments), path.ManagedClrType);
        return descriptor.Paths.Get(key, _ => ResolveCore(rootType, path));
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
        string? classifiedMember = null;
        string? writeOnlyMember = null;
        string? unpersistedMember = null;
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

            var found = FindMember(currentType, segment, path, rootType);
            if (found is null && elementType is not null)
            {
                found = FindMember(elementType, segment, path, rootType);
                if (found is not null) currentType = elementType;
            }
            if (found is null && i > 0 && TryGetStringIndexer(currentType, out var indexer))
            {
                hasDynamic = true;
                inDynamicContext = true;
                dynamicSegments[i] = true;
                canonicalSegments[i] = segment;
                steps[i] = SegmentStep.Dynamic(segment, null, indexer.GetMethod);
                currentType = indexer.PropertyType;
                continue;
            }
            if (found is not { } resolved)
                throw new InvalidFilterFieldException(path.ToString(), rootType, segment);
            var prop = resolved.Property;
            if (resolved.Policy.EncryptAtRest) classifiedMember ??= prop.Name;
            if (resolved.Policy.Wire == Koan.Data.Abstractions.Annotations.WirePolicy.WriteOnly) writeOnlyMember ??= prop.Name;
            if (resolved.Unpersisted) unpersistedMember ??= prop.Name;

            members.Add(prop);
            canonicalSegments[i] = prop.Name;
            dynamicSegments[i] = false;
            steps[i] = SegmentStep.FromProperty(prop, resolved.Get);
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
            ValueReader = BuildReader(steps),
            ClassifiedMember = classifiedMember,
            WriteOnlyMember = writeOnlyMember,
            UnpersistedMember = unpersistedMember
        };
    }

    // A segment on an Entity is its member: the descriptor holds no two names that differ only by case, so its
    // case-insensitive lookup is the exact-then-unambiguous rule below. A nested type that is not an Entity is reflected.
    private static (PropertyInfo Property, Func<object, object?>? Get, Koan.Data.Abstractions.Annotations.FieldPolicy Policy, bool Unpersisted)? FindMember(
        Type type, string segment, FieldPath path, Type rootType)
    {
        if (EntityDescriptor.TryFor(type, out var entity))
            return entity.Member(segment) is { } member
                ? (member.Property, member.Get, member.Policy, member.Has(EntityMemberFlags.Ignored))
                : null;

        return FindProperty(type, segment, path, rootType) is { } prop
            ? (prop, null, Koan.Data.Abstractions.Annotations.FieldPolicy.Resolve(prop),
                prop.IsDefined(typeof(Koan.Data.Abstractions.Annotations.IgnoreStorageAttribute), inherit: true)
                || prop.IsDefined(typeof(System.ComponentModel.DataAnnotations.Schema.NotMappedAttribute), inherit: true))
            : null;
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
        Func<object, object?>? Getter,
        string? Key,
        MethodInfo? TryGetValue,
        MethodInfo? IndexerGet)
    {
        // An Entity member reads through the member table's getter; a nested type's property through reflection.
        public static SegmentStep FromProperty(PropertyInfo property, Func<object, object?>? getter) => new(property, getter, null, null, null);
        public static SegmentStep Dynamic(string key, MethodInfo? tryGetValue, MethodInfo? indexerGet) => new(null, null, key, tryGetValue, indexerGet);

        public object? Read(object current)
        {
            if (Getter is not null) return Getter(current);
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
}
