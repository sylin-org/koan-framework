using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Koan.Core.Json;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Serialization;
using Koan.Data.Core.Scope;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Polymorphism;

/// <summary>Shared <see cref="System.Text.Json"/> wiring and safe Entity-family materialization (DATA-0109).</summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public static class EntityJsonSerialization
{
    private static readonly ConditionalWeakTable<JsonSerializerOptions, ConcurrentDictionary<Type, JsonSerializerOptions>> BypassCache = new();
    private static readonly JsonSerializerOptions _documentOptions = CreateDocumentOptions();

    public static JsonSerializerOptions DocumentOptions => _documentOptions;

    private static JsonSerializerOptions CreateDocumentOptions() => CreateOptions();

    /// <summary>
    /// Creates read-only Entity serializer options over Data's shared JSON contract plus optional contributed
    /// converters (data §6, Serialization — single options owner).
    /// </summary>
    public static JsonSerializerOptions CreateOptions(
        IEnumerable<JsonConverter>? converters = null,
        IEnumerable<DataScopeField>? scopeFields = null,
        Action<JsonSerializerOptions>? configure = null)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DictionaryKeyPolicy = null,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            PreferredObjectCreationHandling = JsonObjectCreationHandling.Replace,
            AllowOutOfOrderMetadataProperties = true,
        };

        if (converters is not null)
        {
            foreach (var converter in converters)
                options.Converters.Add(converter);
        }

        Apply(options, scopeFields);
        configure?.Invoke(options);
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    /// <summary>
    /// Creates read-only Entity serializer options composing converters from ordered
    /// <see cref="IDataJsonConverterContributor"/> instances.
    /// </summary>
    public static JsonSerializerOptions CreateOptions(
        IEnumerable<IDataJsonConverterContributor> contributors,
        IEnumerable<DataScopeField>? scopeFields = null,
        Action<JsonSerializerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(contributors);
        var ordered = contributors
            .OrderBy(static c => c.Order)
            .ThenBy(static c => c.Id, StringComparer.Ordinal)
            .SelectMany(static c => c.Converters);
        return CreateOptions(ordered, scopeFields, configure);
    }

    public static JsonSerializerOptions Apply(
        JsonSerializerOptions options,
        IEnumerable<DataScopeField>? scopeFields = null,
        IReadOnlyDictionary<string, object?>? managedValues = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        // Stored collections replace constructor defaults; appending them duplicates state on every reload.
        options.DictionaryKeyPolicy = null;
        options.PropertyNameCaseInsensitive = true;
        options.PreferredObjectCreationHandling = JsonObjectCreationHandling.Replace;
        options.AllowOutOfOrderMetadataProperties = true;

        if (!options.Converters.Any(static c => c is KoanEnumJsonConverterFactory || c.GetType() == EnumStorageEncoding.ConverterFactory.GetType()))
            options.Converters.Add(EnumStorageEncoding.ConverterFactory);

        if (!options.Converters.Any(static c => c is KoanAdditiveCollectionConverterFactory))
            options.Converters.Add(KoanAdditiveCollectionConverterFactory.Instance);

        if (!options.Converters.Any(static c => c is EntityPolymorphicConverterFactory))
            options.Converters.Insert(0, EntityPolymorphicConverterFactory.Instance);

        var scopeList = scopeFields?
            .GroupBy(static field => field.StorageName, StringComparer.Ordinal)
            .Select(static group => group.First())
            .ToArray();

        var baseResolver = options.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver();
        options.TypeInfoResolver = baseResolver.WithAddedModifier(typeInfo =>
        {
            KoanJsonModifiers.ApplyBase(typeInfo);
            ApplyEntityDocumentContract(typeInfo);
            if (scopeList is { Length: > 0 } || !ManagedFieldRegistry.IsEmpty)
                ManagedFieldJsonInjector.Apply(typeInfo, scopeList, managedValues);
        });

        return options;
    }

    /// <summary>
    /// Attaches <see cref="JsonPolymorphismOptions"/> (<c>TypeDiscriminatorPropertyName = "__koan_type"</c>) onto
    /// OpenAPI / schema <see cref="JsonTypeInfo"/> instances without conflicting with runtime
    /// <see cref="EntityPolymorphicConverterFactory"/>.
    /// </summary>
    public static void ApplyPolymorphismMetadata(JsonTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (typeInfo.Kind != JsonTypeInfoKind.Object) return;
        if (!EntityDescriptor.TryFor(typeInfo.Type, out var descriptor)) return;
        if (!descriptor.IsVariant && !EntityTypeCatalog.HasVariants(descriptor.RootType)) return;

        var familyTypes = EntityTypeCatalog.FamilyTypes(descriptor.RootType)
            .Where(t => !t.IsAbstract && typeInfo.Type.IsAssignableFrom(t))
            .ToArray();
        if (familyTypes.Length == 0) return;

        var poly = new JsonPolymorphismOptions
        {
            TypeDiscriminatorPropertyName = EntityFamilyStorage.TypeField,
            IgnoreUnrecognizedTypeDiscriminators = false,
            UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization,
        };
        foreach (var derived in familyTypes)
        {
            poly.DerivedTypes.Add(new JsonDerivedType(derived, EntityTypeCatalog.TypeId(derived)));
        }

        typeInfo.PolymorphismOptions = poly;
    }

    public static object Materialize(
        JsonObject document,
        Type nominalType,
        JsonSerializerOptions? options = null)
        => MaterializeCore(document, nominalType, options ?? DocumentOptions, useOperationTarget: true);

    /// <summary>
    /// Materializes a record while hydrating an eager store. Bulk hydration must classify every row from storage
    /// alone; one ambient point-read target cannot be applied to unrelated rows in the same file.
    /// </summary>
    public static object MaterializeStored(
        JsonObject document,
        Type nominalType,
        JsonSerializerOptions? options = null)
        => MaterializeCore(document, nominalType, options ?? DocumentOptions, useOperationTarget: false);

    /// <summary>
    /// Serializes an Entity document for framework persistence adjuncts such as backup archives. Runtime shape and
    /// Entity-family identity are always retained.
    /// </summary>
    public static string SerializeDocument(object entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return JsonSerializer.Serialize(entity, entity.GetType(), DocumentOptions);
    }

    /// <summary>
    /// Serializes an Entity into a <see cref="JsonObject"/> without a JSON text round-trip.
    /// </summary>
    public static JsonObject SerializeDocumentObject(object entity)
        => SerializeDocumentNode(entity) as JsonObject
           ?? throw new InvalidDataException(
               $"Entity JSON serialization produced no object for '{entity.GetType().FullName}'.");

    /// <summary>
    /// Serializes an Entity into a typed <see cref="JsonNode"/> tree without a JSON text round-trip.
    /// </summary>
    public static JsonNode SerializeDocumentNode(object entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var utf8 = JsonSerializer.SerializeToUtf8Bytes(entity, entity.GetType(), DocumentOptions);
        return JsonNode.Parse(utf8, new JsonNodeOptions { PropertyNameCaseInsensitive = false })
            ?? throw new InvalidDataException(
                $"Entity node serialization produced no document for '{entity.GetType().FullName}'.");
    }

    /// <summary>
    /// Materializes a document produced by <see cref="SerializeDocumentNode"/> back into an Entity through the
    /// same document serializer and stored-only family classification that persistence restores with (AE-16).
    /// </summary>
    internal static object MaterializeDocument(JsonObject document, Type nominalType)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(nominalType);

        if (!EntityDescriptor.TryFor(nominalType, out _))
        {
            return document.Deserialize(nominalType, DocumentOptions)
                ?? throw new InvalidDataException(
                    $"Entity JSON could not materialize '{nominalType.FullName}'.");
        }

        return MaterializeStored(document, nominalType, DocumentOptions);
    }

    /// <summary>Materializes a framework Entity document through the same safe family catalog as adapters.</summary>
    public static object DeserializeDocument(string json, Type nominalType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        ArgumentNullException.ThrowIfNull(nominalType);
        if (Model.EntityDescriptor.TryFor(nominalType, out var entity) && entity.HasRenamedMembers)
        {
            if (JsonNode.Parse(json) is JsonObject document)
            {
                return MaterializeCore(document, nominalType, DocumentOptions, useOperationTarget: true);
            }
        }
        return JsonSerializer.Deserialize(json, nominalType, DocumentOptions)
            ?? throw new InvalidDataException(
                $"Entity JSON could not materialize '{nominalType.FullName}'.");
    }

    internal static object MaterializeCore(
        JsonObject document,
        Type nominalType,
        JsonSerializerOptions options,
        bool useOperationTarget)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(nominalType);
        ArgumentNullException.ThrowIfNull(options);

        var descriptor = EntityDescriptor.For(nominalType);
        var explicitTarget = descriptor.IsVariant
            ? nominalType
            : useOperationTarget
                ? EntityMaterializationScope.TargetFor(descriptor.RootType)
                : null;

        Type? storedType = null;
        if (document.TryGetPropertyValue(EntityFamilyStorage.TypeField, out var typeNode))
        {
            if (typeNode is not JsonValue jv ||
                !jv.TryGetValue<string>(out var typeId) ||
                string.IsNullOrWhiteSpace(typeId))
            {
                throw new InvalidDataException(
                    $"Entity field '{EntityFamilyStorage.TypeField}' must contain a non-empty string.");
            }

            storedType = EntityTypeCatalog.Resolve(descriptor.RootType, typeId);
        }

        if (descriptor.IsVariant && storedType is not null && !nominalType.IsAssignableFrom(storedType))
        {
            throw new InvalidDataException(
                $"Entity JSON was declared as '{nominalType.FullName}' but storage identifies it as " +
                $"'{storedType.FullName}'. Refuse a cross-variant materialization.");
        }

        var actualType = storedType ?? explicitTarget ?? descriptor.RootType;
        if (!descriptor.RootType.IsAssignableFrom(actualType) ||
            (descriptor.IsVariant && !nominalType.IsAssignableFrom(actualType)))
        {
            throw new InvalidDataException(
                $"Resolved Entity type '{actualType.FullName}' is not assignable to '{descriptor.RootType.FullName}'.");
        }

        var deserializeOptions = GetBypassOptions(options, actualType);
        var targetDocument = document;
        var clonedAlready = false;

        // Avoid leaking the framework discriminator into [JsonExtensionData] if present on actualType.
        if (document.ContainsKey(EntityFamilyStorage.TypeField) && HasExtensionData(actualType, deserializeOptions))
        {
            var copy = (JsonObject)document.DeepClone();
            copy.Remove(EntityFamilyStorage.TypeField);
            targetDocument = copy;
            clonedAlready = true;
        }

        List<(string CanonicalName, string PriorName)>? legacyAliasHits = null;
        if (Model.EntityDescriptor.TryFor(actualType, out var entity) && entity.HasRenamedMembers)
        {
            targetDocument = RewriteLegacyAliases(targetDocument, entity, clonedAlready, ref legacyAliasHits);
        }

        using var nestedLease = EntityPolymorphicConverterFactory.EnterNestedRead();
        using var bypassLease = EntityPolymorphicConverterFactory.BypassOnce(actualType);
        var materialized = targetDocument.Deserialize(actualType, deserializeOptions)
            ?? throw new InvalidDataException(
                $"Entity JSON could not materialize '{actualType.FullName}'.");

        if (legacyAliasHits is not null)
        {
            foreach (var (canonicalName, priorName) in legacyAliasHits)
            {
                Model.LegacyAliasReads.Notify(actualType, canonicalName, priorName, materialized);
            }
        }

        return materialized;
    }

    private static JsonObject RewriteLegacyAliases(
        JsonObject targetDocument,
        Model.EntityDescriptor entity,
        bool clonedAlready,
        ref List<(string CanonicalName, string PriorName)>? hits)
    {
        JsonObject? working = clonedAlready ? targetDocument : null;

        foreach (var alias in entity.Members)
        {
            if (alias.PriorNames.Count == 0) continue;
            var current = working ?? targetDocument;
            var hasCanonical = TryFindProperty(current, alias.Name, caseInsensitive: true, out var canonicalKey, out var canonicalNode)
                && canonicalNode is not null
                && canonicalNode.GetValueKind() != JsonValueKind.Null;
            if (hasCanonical) continue;

            foreach (var prior in alias.PriorNames)
            {
                if (!TryFindLegacyProperty(current, prior, out var matchedKey, out var legacyNode))
                    continue;

                working ??= (JsonObject)targetDocument.DeepClone();
                var targetKey = canonicalKey ?? JsonNamingPolicy.CamelCase.ConvertName(alias.Name);
                working[targetKey] = legacyNode?.DeepClone();
                working.Remove(matchedKey);
                (hits ??= new List<(string, string)>()).Add((alias.Name, prior));
                break;
            }
        }

        return working ?? targetDocument;
    }

    private static bool TryFindLegacyProperty(JsonObject obj, string priorName, out string matchedKey, out JsonNode? value)
    {
        if (obj.TryGetPropertyValue(priorName, out value))
        {
            matchedKey = priorName;
            return true;
        }

        var camel = JsonNamingPolicy.CamelCase.ConvertName(priorName);
        if (!string.Equals(camel, priorName, StringComparison.Ordinal) && obj.TryGetPropertyValue(camel, out value))
        {
            matchedKey = camel;
            return true;
        }

        var pascal = priorName.Length > 0 && char.IsLower(priorName[0])
            ? string.Concat(char.ToUpperInvariant(priorName[0]).ToString(), priorName.AsSpan(1))
            : priorName;
        if (!string.Equals(pascal, priorName, StringComparison.Ordinal) && obj.TryGetPropertyValue(pascal, out value))
        {
            matchedKey = pascal;
            return true;
        }

        matchedKey = string.Empty;
        value = null;
        return false;
    }

    private static bool TryFindProperty(JsonObject obj, string name, bool caseInsensitive, out string? matchedKey, out JsonNode? value)
    {
        if (obj.TryGetPropertyValue(name, out value))
        {
            matchedKey = name;
            return true;
        }

        var camel = JsonNamingPolicy.CamelCase.ConvertName(name);
        if (!string.Equals(camel, name, StringComparison.Ordinal) && obj.TryGetPropertyValue(camel, out value))
        {
            matchedKey = camel;
            return true;
        }

        if (caseInsensitive)
        {
            foreach (var kv in obj)
            {
                if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    matchedKey = kv.Key;
                    value = kv.Value;
                    return true;
                }
            }
        }

        matchedKey = null;
        value = null;
        return false;
    }

    internal static JsonSerializerOptions GetBypassOptions(JsonSerializerOptions options, Type actualType)
    {
        var map = BypassCache.GetOrCreateValue(options);
        return map.GetOrAdd(actualType, static (excludedType, sourceOptions) =>
        {
            var cloned = new JsonSerializerOptions(sourceOptions);
            for (var i = 0; i < cloned.Converters.Count; i++)
            {
                if (cloned.Converters[i] is EntityPolymorphicConverterFactory or BypassEntityTypeConverterFactory)
                {
                    cloned.Converters[i] = new BypassEntityTypeConverterFactory(excludedType);
                }
            }

            if (cloned.TypeInfoResolver is { } resolver)
            {
                cloned.TypeInfoResolver = resolver.WithAddedModifier(typeInfo =>
                {
                    if (typeInfo.Type != excludedType || typeInfo.Kind != JsonTypeInfoKind.Object) return;
                    foreach (var prop in typeInfo.Properties)
                    {
                        if (prop.PropertyType == excludedType && EntityPolymorphicConverterFactory.Instance.CanConvert(excludedType))
                        {
                            prop.CustomConverter ??= EntityPolymorphicConverterFactory.Instance.CreateConverter(excludedType, sourceOptions);
                        }
                    }
                });
            }

            cloned.MakeReadOnly(populateMissingResolver: true);
            return cloned;
        }, options);
    }

    private static bool HasExtensionData(Type type, JsonSerializerOptions options)
    {
        var typeInfo = options.GetTypeInfo(type);
        foreach (var prop in typeInfo.Properties)
        {
            if (prop.IsExtensionData) return true;
        }
        return false;
    }

    private static void ApplyEntityDocumentContract(JsonTypeInfo typeInfo)
    {
        if (typeInfo.Kind != JsonTypeInfoKind.Object) return;

        var isEntity = EntityDescriptor.TryFor(typeInfo.Type, out _);

        foreach (var prop in typeInfo.Properties)
        {
            if (prop.IsExtensionData)
            {
                if (isEntity && prop.Get is { } originalGet)
                {
                    var entityType = typeInfo.Type;
                    prop.Get = target =>
                    {
                        var value = originalGet(target);
                        ValidateExtensionData(entityType, value);
                        return value;
                    };
                }
                continue;
            }

            if (prop.AttributeProvider is MemberInfo member &&
                (member.IsDefined(typeof(IgnoreStorageAttribute), inherit: true) ||
                 member.IsDefined(typeof(NotMappedAttribute), inherit: true)))
            {
                prop.ShouldSerialize = static (_, _) => false;
                prop.Get = null;
                prop.Set = null;
                prop.IsRequired = false;
                continue;
            }

            if (isEntity && string.Equals(prop.Name, EntityFamilyStorage.TypeField, StringComparison.OrdinalIgnoreCase))
            {
                var clrName = (prop.AttributeProvider as MemberInfo)?.Name ?? prop.Name;
                throw new InvalidOperationException(
                    $"Entity '{typeInfo.Type.FullName}' maps member '{clrName}' to reserved " +
                    $"persistence field '{EntityFamilyStorage.TypeField}'. Rename or remap that member.");
            }

            // Restore state whose setter is not public, so an Entity round-trips through storage symmetrically.
            if (prop.Set is null && prop.AttributeProvider is PropertyInfo declared)
            {
                var setter = declared.GetSetMethod(nonPublic: true);
                if (setter is not null)
                {
                    prop.Set = CompileSetter(typeInfo.Type, declared, setter);
                }
            }
        }
    }

    private static Action<object, object?> CompileSetter(Type targetType, PropertyInfo property, MethodInfo setter)
    {
        var instanceParam = Expression.Parameter(typeof(object), "target");
        var valueParam = Expression.Parameter(typeof(object), "value");
        var declaring = property.DeclaringType ?? targetType;
        var instance = declaring.IsValueType
            ? (Expression)Expression.Unbox(instanceParam, declaring)
            : Expression.Convert(instanceParam, declaring);
        var value = Expression.Convert(valueParam, property.PropertyType);
        return Expression.Lambda<Action<object, object?>>(Expression.Call(instance, setter, value), instanceParam, valueParam).Compile();
    }

    private static void ValidateExtensionData(Type entityType, object? value)
    {
        if (value is null) return;

        switch (value)
        {
            case JsonObject jsonObj:
                foreach (var kvp in jsonObj)
                    CheckExtensionKey(entityType, kvp.Key);
                break;
            case IDictionary dict:
                foreach (var key in dict.Keys)
                    CheckExtensionKey(entityType, key?.ToString());
                break;
            case IEnumerable<KeyValuePair<string, JsonElement>> jePairs:
                foreach (var kvp in jePairs)
                    CheckExtensionKey(entityType, kvp.Key);
                break;
            case IEnumerable<KeyValuePair<string, object?>> objPairs:
                foreach (var kvp in objPairs)
                    CheckExtensionKey(entityType, kvp.Key);
                break;
        }
    }

    private static void CheckExtensionKey(Type entityType, string? key)
    {
        if (string.Equals(key, EntityFamilyStorage.TypeField, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Entity '{entityType.FullName}' contains extension data for reserved persistence field " +
                $"'{EntityFamilyStorage.TypeField}'. Remove that key; Koan owns it for Entity-family identity.");
        }
    }

    private sealed class BypassEntityTypeConverterFactory(Type excludedType) : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert)
            => typeToConvert != excludedType && EntityPolymorphicConverterFactory.Instance.CanConvert(typeToConvert);

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
            => EntityPolymorphicConverterFactory.Instance.CreateConverter(typeToConvert, options);
    }
}
