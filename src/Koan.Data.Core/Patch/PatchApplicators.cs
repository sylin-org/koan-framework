using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Koan.Core.Json;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Patch;

/// <summary>Applies RFC 7386 merge-patch intent by restoring a merged Entity document, never by editing the live target.</summary>
public sealed class MergePatchApplicator<TEntity>
{
    private readonly JsonNode _patch;
    private readonly MergePatchNullPolicy _nulls;

    public MergePatchApplicator(JsonNode patch, MergePatchNullPolicy nulls)
    {
        _patch = patch ?? throw new ArgumentNullException(nameof(patch));
        _nulls = nulls;
    }

    public MergePatchApplicator(object patch, MergePatchNullPolicy nulls)
        : this(EntityPatchDocument.ToPatchNode(patch), nulls)
    {
    }

    /// <summary>
    /// Returns a working copy of <paramref name="target"/> with the patch applied. The target is only read, so a
    /// refused, malformed, or non-convertible patch leaves it exactly as it was and throws before any save.
    /// </summary>
    public TEntity ApplyToCopy(TEntity target)
    {
        if (target is null) throw new ArgumentNullException(nameof(target));
        if (_patch is not JsonObject patchObject) throw new ArgumentException("Merge-patch payload must be an object");
        return (TEntity)EntityPatchDocument.Apply(EntityPatchDocument.MergeNulls(_nulls), target, patchObject);
    }
}

/// <summary>Applies partial-JSON intent by restoring a merged Entity document, never by editing the live target.</summary>
public sealed class PartialJsonApplicator<TEntity>
{
    private readonly JsonNode _patch;
    private readonly PartialJsonNullPolicy _nulls;

    public PartialJsonApplicator(JsonNode patch, PartialJsonNullPolicy nulls)
    {
        _patch = patch ?? throw new ArgumentNullException(nameof(patch));
        _nulls = nulls;
    }

    public PartialJsonApplicator(object patch, PartialJsonNullPolicy nulls)
        : this(EntityPatchDocument.ToPatchNode(patch), nulls)
    {
    }

    /// <summary>
    /// Returns a working copy of <paramref name="target"/> with the patch applied. The target is only read, so a
    /// refused, malformed, or non-convertible patch leaves it exactly as it was and throws before any save.
    /// </summary>
    public TEntity ApplyToCopy(TEntity target)
    {
        if (target is null) throw new ArgumentNullException(nameof(target));
        if (_patch is not JsonObject patchObject) throw new ArgumentException("Partial JSON payload must be an object");
        return (TEntity)EntityPatchDocument.Apply(EntityPatchDocument.PartialNulls(_nulls), target, patchObject);
    }
}

/// <summary>
/// One typed merge engine behind both applicators (AE-16): every supplied member (including every member of a
/// newly created object, dictionary entry, or array element) is admitted against native <see cref="KoanJson.CreateAdmissionOptions"/>
/// writable contracts with the Entity document's wire names, merged into the target's own serialized document, and
/// restored through <see cref="EntityJsonSerialization"/>, the same owner persistence reads with. Additive collections,
/// private stored state, siblings, identity and family shape survive; and patch admission stays distinct from
/// persistence restoration, so a private setter the document restores is not permission for a caller to assign it.
/// </summary>
internal static class EntityPatchDocument
{
    internal static readonly JsonSerializerOptions AdmissionOptions = CreateAdmissionOptions();

    private static JsonSerializerOptions CreateAdmissionOptions()
    {
        var options = KoanJson.CreateAdmissionOptions();
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    internal static JsonNode ToPatchNode(object patch)
    {
        ArgumentNullException.ThrowIfNull(patch);
        return patch switch
        {
            JsonNode node => node,
            JsonElement element => JsonNode.Parse(element.GetRawText()) ?? JsonValue.Create((string?)null)!,
            JsonDocument doc => JsonNode.Parse(doc.RootElement.GetRawText()) ?? JsonValue.Create((string?)null)!,
            _ => JsonSerializer.SerializeToNode(patch, patch.GetType(), EntityJsonSerialization.DocumentOptions)
                 ?? throw new ArgumentException($"Patch payload of type '{patch.GetType().FullName}' serialized to null.")
        };
    }

    public static object Apply(NullPolicy nulls, object target, JsonObject patch)
    {
        var document = EntityJsonSerialization.SerializeDocumentObject(target);
        MergeObject(document, patch, target.GetType(), nulls);
        return EntityJsonSerialization.MaterializeDocument(document, target.GetType());
    }

    internal static NullPolicy MergeNulls(MergePatchNullPolicy policy) => NullPolicy.ForMerge(policy);
    internal static NullPolicy PartialNulls(PartialJsonNullPolicy policy) => NullPolicy.ForPartial(policy);

    private static void MergeObject(JsonObject document, JsonObject patch, Type objectType, NullPolicy nulls)
    {
        var family = EntityDescriptor.TryFor(objectType, out _);
        var typeInfo = AdmissionOptions.GetTypeInfo(objectType);
        if (typeInfo.Kind != JsonTypeInfoKind.Object)
            throw new ArgumentException($"'{objectType.FullName}' does not accept object patch members.");

        var identity = family
            ? objectType.GetProperty("Id", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            : null;
        var hasExtensionData = typeInfo.Properties.Any(static p => p.IsExtensionData);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var member in patch)
        {
            var property = Resolve(typeInfo, member.Key);
            var clrName = property is not null ? ClrName(property) : null;

            if (family && (IsReservedName(member.Key) ||
                           (clrName is not null && identity is not null &&
                            string.Equals(clrName, identity.Name, StringComparison.Ordinal))))
            {
                throw new InvalidOperationException(
                    $"Patch member '{member.Key}' changes Entity identity or family shape. Remove it; the route id and " +
                    $"'{EntityFamilyStorage.TypeField}' are immutable under patch.");
            }

            if (property is not null && !seen.Add(clrName!))
            {
                throw new InvalidOperationException(
                    $"Patch member '{member.Key}' repeats an already-patched member of '{objectType.Name}'. " +
                    "Members match case-insensitively; send one unambiguous name.");
            }

            if (property is null)
            {
                if (hasExtensionData)
                    document[member.Key] = member.Value?.DeepClone();
                continue;
            }

            if (!CallerWritable(property)) continue;
            MergeMember(document, property.Name, member.Value, property.PropertyType, nulls);
        }
    }

    private static void MergeMember(JsonObject owner, string name, JsonNode? value, Type memberType, NullPolicy nulls)
    {
        if (value is null)
        {
            nulls.ApplyMember(owner, name, memberType);
            return;
        }

        MergeInto(owner, name, value, memberType, nulls);
    }

    private static void MergeInto(JsonObject owner, string name, JsonNode value, Type declaredType, NullPolicy nulls)
    {
        if (IsRawData(declaredType))
        {
            owner[name] = value.DeepClone();
            return;
        }

        var typeInfo = AdmissionOptions.GetTypeInfo(declaredType);
        if (typeInfo.Kind == JsonTypeInfoKind.Dictionary && value is JsonObject dictPatch)
        {
            owner.TryGetPropertyValue(name, out var existingNode);
            var entries = existingNode as JsonObject;
            var valueType = typeInfo.ElementType ?? typeof(object);
            if (entries is null)
            {
                owner[name] = AdmitDictionary(dictPatch, valueType, nulls);
                return;
            }

            foreach (var entry in dictPatch)
            {
                if (entry.Value is null)
                {
                    nulls.ApplyDictionaryEntry(entries, entry.Key, valueType);
                    continue;
                }

                MergeInto(entries, entry.Key, entry.Value, valueType, nulls);
            }

            return;
        }

        if (TryGetCollectionElementType(declaredType, typeInfo, out var itemType) && value is JsonArray arrPatch)
        {
            owner[name] = AdmitArray(arrPatch, itemType, nulls);
            return;
        }

        if (typeInfo.Kind == JsonTypeInfoKind.Object && value is JsonObject objPatch)
        {
            owner.TryGetPropertyValue(name, out var existingChild);
            if (existingChild is JsonObject child)
            {
                MergeObject(child, objPatch, GoverningType(declaredType, child), nulls);
                return;
            }

            owner[name] = AdmitObject(objPatch, declaredType, nulls);
            return;
        }

        owner[name] = value.DeepClone();
    }

    /// <summary>Builds an admitted subtree for a position with no stored value: nothing is restored that the caller could not assign.</summary>
    private static JsonNode? AdmitValue(JsonNode? value, Type declaredType, NullPolicy nulls)
    {
        if (value is null) return null;
        if (IsRawData(declaredType)) return value.DeepClone();

        var typeInfo = AdmissionOptions.GetTypeInfo(declaredType);
        if (typeInfo.Kind == JsonTypeInfoKind.Dictionary && value is JsonObject dictPatch)
            return AdmitDictionary(dictPatch, typeInfo.ElementType ?? typeof(object), nulls);

        if (TryGetCollectionElementType(declaredType, typeInfo, out var itemType) && value is JsonArray arrPatch)
            return AdmitArray(arrPatch, itemType, nulls);

        if (typeInfo.Kind == JsonTypeInfoKind.Object && value is JsonObject objPatch)
            return AdmitObject(objPatch, declaredType, nulls);

        return value.DeepClone();
    }

    private static JsonObject AdmitDictionary(JsonObject patch, Type valueType, NullPolicy nulls)
    {
        var admitted = new JsonObject();
        foreach (var entry in patch)
        {
            if (entry.Value is null)
            {
                nulls.ApplyDictionaryEntry(admitted, entry.Key, valueType);
                continue;
            }

            MergeInto(admitted, entry.Key, entry.Value, valueType, nulls);
        }

        return admitted;
    }

    private static JsonArray AdmitArray(JsonArray patch, Type? itemType, NullPolicy nulls)
    {
        var admitted = new JsonArray();
        foreach (var item in patch)
        {
            admitted.Add(item is null || itemType is null
                ? item?.DeepClone()
                : AdmitValue(item, itemType, nulls));
        }

        return admitted;
    }

    private static JsonObject AdmitObject(JsonObject patch, Type objectType, NullPolicy nulls)
    {
        if (objectType.IsAbstract || objectType.IsInterface)
        {
            throw new InvalidOperationException(
                $"Patch creates a '{objectType.FullName}' value, but no stored value exists to resolve a concrete type. " +
                "Patch the concrete value where it is already stored; a caller cannot choose the runtime shape.");
        }

        var admitted = new JsonObject();
        MergeObject(admitted, patch, objectType, nulls);
        return admitted;
    }

    private static bool TryGetCollectionElementType(Type declaredType, JsonTypeInfo typeInfo, out Type? elementType)
    {
        if (typeInfo.Kind == JsonTypeInfoKind.Enumerable)
        {
            elementType = typeInfo.ElementType;
            return true;
        }

        if (KoanAdditiveCollectionConverterFactory.TryGetElementType(declaredType, out var additiveElement))
        {
            elementType = additiveElement;
            return true;
        }

        elementType = null;
        return false;
    }

    internal static JsonPropertyInfo? Resolve(JsonTypeInfo typeInfo, string name)
    {
        JsonPropertyInfo? insensitive = null;
        foreach (var property in typeInfo.Properties)
        {
            if (property.IsExtensionData) continue;
            if (string.Equals(property.Name, name, StringComparison.Ordinal)) return property;
            if (insensitive is null && string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                insensitive = property;
        }
        return insensitive;
    }

    internal static string ClrName(JsonPropertyInfo property)
        => (property.AttributeProvider as MemberInfo)?.Name ?? property.Name;

    /// <summary>Native STJ admission: a member is patchable only when public code could assign it.</summary>
    internal static bool CallerWritable(JsonPropertyInfo property)
    {
        if (property.IsExtensionData || property.Set is null) return false;
        if (property.AttributeProvider is not PropertyInfo declared) return true;
        return declared.GetSetMethod(nonPublic: false) is not null;
    }

    internal static bool IsReservedName(string name)
        => string.Equals(name, "Id", StringComparison.OrdinalIgnoreCase)
           || string.Equals(name, EntityFamilyStorage.TypeField, StringComparison.OrdinalIgnoreCase);

    /// <summary>The stored document governs a family member: its own discriminator resolves the admitting shape, never caller input.</summary>
    internal static Type GoverningType(Type memberType, JsonObject child)
    {
        if (!EntityDescriptor.TryFor(memberType, out var descriptor) ||
            !child.TryGetPropertyValue(EntityFamilyStorage.TypeField, out var hint) ||
            hint is not JsonValue jv ||
            !jv.TryGetValue<string>(out var typeId) ||
            string.IsNullOrWhiteSpace(typeId))
        {
            return memberType;
        }

        return EntityTypeCatalog.Resolve(descriptor.RootType, typeId);
    }

    internal static bool IsRawData(Type type)
        => type == typeof(object)
           || typeof(JsonNode).IsAssignableFrom(type)
           || type == typeof(JsonElement)
           || type == typeof(JsonDocument);

    internal static JsonNode? ClrDefault(Type type)
    {
        if (type.IsEnum)
        {
            var zero = Enum.ToObject(type, 0);
            return Enum.IsDefined(type, zero)
                ? JsonValue.Create(EnumStorageEncoding.Format((Enum)zero))
                : JsonValue.Create(0);
        }

        return JsonSerializer.SerializeToNode(
            Activator.CreateInstance(type)!,
            type,
            EntityJsonSerialization.DocumentOptions);
    }

    /// <summary>
    /// Null semantics per patch kind. Typed members default explicitly (merge) or assign null (partial); dictionary
    /// entries are removed: data keys carry removal natively, so member defaulting never rewrites them.
    /// </summary>
    internal readonly struct NullPolicy
    {
        private readonly MergePatchNullPolicy? _merge;
        private readonly PartialJsonNullPolicy? _partial;

        private NullPolicy(MergePatchNullPolicy? merge, PartialJsonNullPolicy? partial)
        {
            _merge = merge;
            _partial = partial;
        }

        public static NullPolicy ForMerge(MergePatchNullPolicy policy) => new(policy, null);
        public static NullPolicy ForPartial(PartialJsonNullPolicy policy) => new(null, policy);

        public void ApplyMember(JsonObject owner, string name, Type memberType)
        {
            if (_partial is { } partial)
            {
                switch (partial)
                {
                    case PartialJsonNullPolicy.Ignore:
                        return;
                    case PartialJsonNullPolicy.Reject:
                        throw new InvalidOperationException($"Null not allowed for property '{name}' in partial JSON mode.");
                    default:
                        owner[name] = null;
                        return;
                }
            }

            var nonNullable = memberType.IsValueType && Nullable.GetUnderlyingType(memberType) is null;
            if (nonNullable && _merge == MergePatchNullPolicy.Reject)
            {
                throw new InvalidOperationException(
                    $"Null not allowed for non-nullable property '{name}' in merge-patch mode. Remove the member, or make the property nullable.");
            }

            // RFC 7386 removal must not resurrect constructor seeds: non-nullable members take an explicit CLR
            // default; nullable and reference members take an explicit null.
            owner[name] = nonNullable ? ClrDefault(memberType) : null;
        }

        public void ApplyDictionaryEntry(JsonObject entries, string key, Type valueType)
        {
            if (_partial is { } partial)
            {
                switch (partial)
                {
                    case PartialJsonNullPolicy.Ignore:
                        return;
                    case PartialJsonNullPolicy.Reject:
                        throw new InvalidOperationException($"Null not allowed for key '{key}' in partial JSON mode.");
                    default:
                        entries[key] = null;
                        return;
                }
            }

            if (valueType.IsValueType && Nullable.GetUnderlyingType(valueType) is null &&
                _merge == MergePatchNullPolicy.Reject)
            {
                throw new InvalidOperationException(
                    $"Null not allowed for non-nullable dictionary value '{key}' in merge-patch mode. Remove the entry, or make the value nullable.");
            }

            entries.Remove(key);
        }
    }
}
