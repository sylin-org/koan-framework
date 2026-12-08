using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Scope;

namespace Koan.Data.Core;

/// <summary>
/// The one shared managed-field ⇄ JSON bridge (ARCH-0103 §5, §9). Centralizes how invisible <c>__</c>-keys
/// (<see cref="ManagedFieldRegistry"/> and <see cref="DataScopeField"/>) ride a serialized record:
/// <list type="bullet">
/// <item><b>Document &amp; relational serializers</b> invoke <see cref="Apply"/> from a
/// <see cref="DefaultJsonTypeInfoResolver"/> modifier, adding serialize-only synthetic
/// <see cref="JsonPropertyInfo"/> members reading <see cref="ManagedFieldWriteScope.Effective"/>.</item>
/// <item><b>JSON-text stores</b> (Json and Redis) use <see cref="InjectManaged"/> / <see cref="ExtractManaged"/>
/// to stamp and extract explicit per-record managed dictionaries on <see cref="JsonObject"/> documents.</item>
/// </list>
/// </summary>
public static class ManagedFieldJsonInjector
{
    /// <summary>
    /// Appends one synthetic, serialize-only <see cref="JsonPropertyInfo"/> per managed field applicable to
    /// <paramref name="typeInfo"/>, reading its value from <see cref="ManagedFieldWriteScope.Effective"/>.
    /// No-op when no managed or scope fields apply.
    /// </summary>
    public static void Apply(
        JsonTypeInfo typeInfo,
        IReadOnlyList<DataScopeField>? scopeFields = null,
        IReadOnlyDictionary<string, object?>? managedValues = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (typeInfo.Kind != JsonTypeInfoKind.Object) return;

        var managed = ManagedFieldRegistry.ForType(typeInfo.Type);
        if (managed.Count == 0 && (scopeFields is null || scopeFields.Count == 0)) return;

        foreach (var d in managed)
            AddSyntheticProperty(typeInfo, d.StorageName, d.ClrType, managedValues);

        if (scopeFields is not null)
        {
            foreach (var field in scopeFields)
                AddSyntheticProperty(typeInfo, field.StorageName, field.ClrType, managedValues);
        }
    }

    private static void AddSyntheticProperty(
        JsonTypeInfo typeInfo,
        string name,
        Type clrType,
        IReadOnlyDictionary<string, object?>? values)
    {
        EntityFamilyStorage.EnsureFieldAvailable(name, "A framework-managed field");
        if (typeInfo.Properties.Any(p => string.Equals(p.Name, name, StringComparison.Ordinal)))
            return;

        // System.Text.Json invokes Getter before ShouldSerialize, so a non-nullable value type (e.g. bool __deleted)
        // would throw NullReferenceException when unboxing null on normal writes where the field is absent. A value-type
        // field is therefore declared as object: the getter's null is legal, and a present value is written through the
        // converter of its runtime type, exactly as the typed property wrote it. Nothing builds Nullable<T> at run time,
        // which NativeAOT cannot do for a value type it did not compile (ARCH-0150). The property is serialize-only.
        var propertyType = clrType.IsValueType && !clrType.IsByRefLike
            ? typeof(object)
            : clrType;
        var prop = typeInfo.CreateJsonPropertyInfo(propertyType, name);
        prop.Get = _ => values is { } s && s.TryGetValue(name, out var v) ? v : null;
        prop.Set = null;
        prop.ShouldSerialize = (_, _) =>
            values is { } s && s.TryGetValue(name, out var v) && v is not null;
        typeInfo.Properties.Add(prop);
    }

    /// <summary>
    /// Merges a record's stamped managed values onto its serialized <see cref="JsonObject"/> as top-level <c>__</c>-keys.
    /// </summary>
    public static void InjectManaged(
        JsonObject doc,
        IReadOnlyDictionary<string, object?>? managed,
        JsonSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (managed is null || managed.Count == 0) return;

        var serializerOptions = options ?? EntityJsonSerialization.DocumentOptions;
        foreach (var kv in managed)
        {
            EntityFamilyStorage.EnsureFieldAvailable(kv.Key, "A framework-managed field");
            doc[kv.Key] = kv.Value is null
                ? null
                : JsonSerializer.SerializeToNode(kv.Value, kv.Value.GetType(), serializerOptions);
        }
    }

    /// <summary>
    /// Extracts the <c>__</c>-keys declared for <paramref name="entityType"/> back out of a serialized
    /// <see cref="JsonObject"/> into a managed dictionary. Returns <c>null</c> off-axis.
    /// </summary>
    public static IReadOnlyDictionary<string, object?>? ExtractManaged(
        JsonObject doc,
        Type entityType,
        IEnumerable<DataScopeField>? scopeFields = null,
        JsonSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(entityType);

        var managed = ManagedFieldRegistry.ForType(entityType);
        var scoped = scopeFields as IReadOnlyCollection<DataScopeField>
            ?? scopeFields?.ToArray()
            ?? [];
        if (managed.Count == 0 && scoped.Count == 0) return null;

        var serializerOptions = options ?? EntityJsonSerialization.DocumentOptions;
        Dictionary<string, object?>? dict = null;

        foreach (var d in managed)
        {
            EntityFamilyStorage.EnsureFieldAvailable(d.StorageName, "A framework-managed field");
            if (!doc.TryGetPropertyValue(d.StorageName, out var tok)) continue;
            dict ??= new Dictionary<string, object?>(StringComparer.Ordinal);
            dict[d.StorageName] = tok is null ? null : tok.Deserialize(d.ClrType, serializerOptions);
        }

        foreach (var field in scoped)
        {
            EntityFamilyStorage.EnsureFieldAvailable(field.StorageName, $"Scope dimension '{field.DimensionId}'");
            if (dict?.ContainsKey(field.StorageName) == true) continue;
            if (!doc.TryGetPropertyValue(field.StorageName, out var tok)) continue;
            dict ??= new Dictionary<string, object?>(StringComparer.Ordinal);
            dict[field.StorageName] = tok is null ? null : tok.Deserialize(field.ClrType, serializerOptions);
        }

        return dict;
    }
}
