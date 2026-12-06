using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Optimization;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Scope;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Koan.Data.Connector.Mongo.Runtime;

internal sealed class MongoBsonDocumentCodec<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private static readonly EntityDescriptor Descriptor = EntityDescriptor.For(typeof(TEntity));

    private readonly MappingPlan? _mapping;
    private readonly JsonSerializerOptions _json;
    private readonly JsonSerializerOptions _writeMetadata;
    private readonly IReadOnlyList<DataScopeField> _managedScopeFields;
    private readonly string _identityJsonName;

    public MongoBsonDocumentCodec(
        IServiceProvider services,
        string source,
        MappingPlan? mapping,
        Action<JsonSerializerOptions>? configureJson = null)
    {
        _mapping = mapping;
        Optimization = Descriptor.StorageOptimization;
        IdentityName = Descriptor.Identity.Name;
        var scope = services.GetRequiredService<DataScopePlan>().For(typeof(TEntity));
        if (mapping is not null)
        {
            if (mapping.Identity.IsGenerated)
                throw new MappingCompilationException(source, typeof(TEntity),
                    "MongoDB provider-generated mapped Entity identities are not claimed.");
            if (scope.HasLogicalFields || ManagedFieldRegistry.ForType(typeof(TEntity)).Count != 0)
                throw new MappingCompilationException(source, typeof(TEntity),
                    "Explicit MongoDB maps cannot preserve framework-managed row fields. Use a managed map or a separate source/container axis.");
        }

        _managedScopeFields = scope.Fields;
        ScopeFields = scope.Fields.Select(static field => field.StorageName).ToArray();
        _identityJsonName = Stored(IdentityName);

        _json = EntityJsonSerialization.CreateOptions(
            ComparableScalarEncoding.JsonConverters(),
            scope.Fields,
            configureJson);

        _writeMetadata = EntityJsonSerialization.CreateOptions(
            ComparableScalarEncoding.JsonConverters(),
            scope.Fields,
            options =>
            {
                configureJson?.Invoke(options);
                for (var i = options.Converters.Count - 1; i >= 0; i--)
                {
                    if (options.Converters[i] is EntityPolymorphicConverterFactory)
                        options.Converters.RemoveAt(i);
                }
            });
    }

    public StorageOptimizationInfo Optimization { get; }
    public IReadOnlyList<string> ScopeFields { get; }
    public string IdentityName { get; }
    public bool IsMapped => _mapping is not null;
    public MappingPlan? Mapping => _mapping;
    public StorageAddress? MappedContainer => _mapping?.Container;

    public BsonDocument Write(StoredRecord<TEntity> record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (_mapping is not null)
        {
            var mappedDocument = new BsonDocument();
            foreach (var value in _mapping.Write(record.Entity).Values)
                MongoValues.Set(mappedDocument, value.Path, MongoValues.FromNeutral(value.Value));
            return mappedDocument;
        }

        var document = ToBson(record.Entity) as BsonDocument
            ?? throw new InvalidDataException($"MongoDB serialization of '{typeof(TEntity).FullName}' did not produce an object.");

        if (record.Managed is { Count: > 0 })
        {
            foreach (var entry in record.Managed)
                document[entry.Key] = MongoValues.FromNeutral(entry.Value);
        }

        var identityElement = document.FirstOrDefault(e =>
            string.Equals(e.Name, _identityJsonName, StringComparison.OrdinalIgnoreCase));
        if (identityElement.Name is null)
        {
            throw new InvalidDataException(
                $"MongoDB could not locate identity '{IdentityName}' while serializing '{typeof(TEntity).FullName}'.");
        }
        document.Remove(identityElement.Name);
        document[Infrastructure.Constants.Storage.Identity] = identityElement.Value;
        return document;
    }

    public UpdateDefinition<BsonDocument> Update(TEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (_mapping is null)
            throw new InvalidOperationException("Managed MongoDB documents use replacement writes.");
        var updates = _mapping.Write(entity).Values.Select(value =>
        {
            var path = MongoValues.Path(value.Path);
            var encoded = MongoValues.FromNeutral(value.Value);
            return string.Equals(path, Infrastructure.Constants.Storage.Identity, StringComparison.Ordinal)
                ? Builders<BsonDocument>.Update.SetOnInsert(path, encoded)
                : Builders<BsonDocument>.Update.Set(path, encoded);
        });
        return Builders<BsonDocument>.Update.Combine(updates);
    }

    public StoredRecord<TEntity> Read(BsonDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (_mapping is not null)
        {
            var values = new List<MappedValue>(_mapping.Bindings.Count);
            foreach (var binding in _mapping.Bindings)
            {
                if (MongoValues.TryGet(document, binding.PhysicalPath, out var value))
                    values.Add(new MappedValue(
                        binding.Id,
                        binding.PhysicalPath,
                        binding.Shape,
                        MongoValues.ToNeutral(value)));
            }
            return new StoredRecord<TEntity>(_mapping.Hydrate<TEntity>(values));
        }

        var payload = MongoValues.ToJsonNode(document) as JsonObject
            ?? throw new InvalidDataException($"MongoDB returned an empty document for '{typeof(TEntity).FullName}'.");
        var managed = ManagedFieldJsonInjector.ExtractManaged(payload, typeof(TEntity), _managedScopeFields);
        if (payload.TryGetPropertyValue(Infrastructure.Constants.Storage.Identity, out var identity))
        {
            payload.Remove(Infrastructure.Constants.Storage.Identity);
            payload[_identityJsonName] = identity;
        }
        var entity = (TEntity)EntityJsonSerialization.MaterializeStored(payload, typeof(TEntity), _json);
        return new StoredRecord<TEntity>(entity, managed);
    }

    public FilterDefinition<BsonDocument> Identity(RecordKey<TKey> key)
        => Identity(key.Identity);

    public FilterDefinition<BsonDocument> Identity(TKey id)
    {
        if (_mapping is null)
            return Builders<BsonDocument>.Filter.Eq(
                Infrastructure.Constants.Storage.Identity,
                MongoValues.FromNeutral(id));
        return Identity(_mapping.WriteIdentity(id));
    }

    public FilterDefinition<BsonDocument> WriteGuard(IReadOnlyDictionary<string, object?>? managed)
    {
        if (managed is not { Count: > 0 }) return FilterDefinition<BsonDocument>.Empty;
        var filters = managed.Select(value => Builders<BsonDocument>.Filter.Eq(
            value.Key,
            MongoValues.FromNeutral(value.Value)));
        return Builders<BsonDocument>.Filter.And(filters);
    }

    public string Field(FieldPath path, ResolvedField resolved, MappingConsumer consumer)
    {
        if (resolved.IsManaged) return resolved.StorageName!;
        if (_mapping is not null)
        {
            if (resolved.DynamicSegments is { } mappedDynamic && mappedDynamic.Count == path.Segments.Count)
            {
                var firstDynamic = -1;
                for (var i = 0; i < mappedDynamic.Count; i++)
                {
                    if (mappedDynamic[i]) { firstDynamic = i; break; }
                }
                if (firstDynamic > 0)
                {
                    var prefixUse = _mapping.Use(MappingPath.Of(path.Segments.Take(firstDynamic).ToArray()), consumer);
                    var baseBson = MongoValues.Path(prefixUse.Bindings.Single().PhysicalPath);
                    return baseBson + "." + string.Join('.', path.Segments.Skip(firstDynamic));
                }
            }
            var use = _mapping.Use(MappingPath.Of(path.Segments.ToArray()), consumer);
            return MongoValues.Path(use.Bindings.Single().PhysicalPath);
        }
        if (path.Segments.Count == 1 && string.Equals(path.Leaf, IdentityName, StringComparison.Ordinal))
            return Infrastructure.Constants.Storage.Identity;
        if (resolved.DynamicSegments is { } dynamicSegments && dynamicSegments.Count == path.Segments.Count)
        {
            return string.Join('.', path.Segments.Select((segment, index) =>
                dynamicSegments[index] ? segment : Stored(segment)));
        }
        return string.Join('.', path.Segments.Select(Stored));
    }

    public string ResolveMemberPath(string memberPath)
    {
        var path = FieldPath.Of(memberPath);
        var resolved = FieldPathResolver.Resolve(typeof(TEntity), path);
        return Field(resolved.CanonicalPath ?? path, resolved, MappingConsumer.Projection);
    }

    public string? LegacyIndexField(FieldPath path)
    {
        if (_mapping is not null) return null;
        if (path.Segments.Count == 1 && string.Equals(path.Leaf, IdentityName, StringComparison.Ordinal)) return null;
        var legacy = string.Join('.', path.Segments.Select(LegacyIndexName));
        return string.Equals(legacy, string.Join('.', path.Segments.Select(Stored)), StringComparison.Ordinal) ? null : legacy;
    }

    public BsonDocument? CollectionOrderExpression(MemberPath path, SortAggregation aggregation)
    {
        ArgumentNullException.ThrowIfNull(path);
        var accumulator = aggregation switch
        {
            SortAggregation.Max or SortAggregation.None => "$max",
            SortAggregation.Min => "$min",
            _ => null
        };
        if (accumulator is null || _mapping is not null) return null;

        var boundary = path.CollectionSegmentIndex;
        if (boundary <= 0 || boundary >= path.Members.Count) return null;
        for (var index = boundary; index < path.Members.Count; index++)
            if (IsCollectionMember(path.Members[index])) return null;

        var array = string.Join('.', path.Members.Take(boundary).Select(static member => Stored(member.Name)));
        var leaf = string.Join('.', path.Members.Skip(boundary).Select(static member => Stored(member.Name)));
        return new BsonDocument(accumulator, new BsonDocument("$map", new BsonDocument
        {
            ["input"] = new BsonDocument("$ifNull", new BsonArray { "$" + array, new BsonArray() }),
            ["as"] = "koanElement",
            ["in"] = (Nullable.GetUnderlyingType(path.ValueType) ?? path.ValueType).IsEnum
                ? EnumOrderExpression("$$koanElement." + leaf, path.ValueType)
                : new BsonString("$$koanElement." + leaf)
        }));
    }

    private static bool IsCollectionMember(MemberInfo member)
    {
        var type = member switch
        {
            PropertyInfo property => property.PropertyType,
            FieldInfo field => field.FieldType,
            _ => typeof(object)
        };
        return type != typeof(string) && type != typeof(byte[]) &&
               typeof(System.Collections.IEnumerable).IsAssignableFrom(type);
    }

    public BsonValue FilterValue(FieldPath path, ResolvedField resolved, object? value)
    {
        var converted = FilterValueConverter.Convert(value, resolved.ComparableType);
        if (_mapping is not null && !resolved.TargetsCollection)
        {
            var binding = _mapping.Use(MappingPath.Of(path.Segments.ToArray()), MappingConsumer.Filter).Bindings.Single();
            converted = binding.Encode(converted);
        }
        return MongoValues.FromNeutral(converted);
    }

    public bool UsesEnumNames(FieldPath path, ResolvedField resolved, MappingConsumer consumer = MappingConsumer.Filter)
        => (Nullable.GetUnderlyingType(resolved.ComparableType) ?? resolved.ComparableType).IsEnum
            && (_mapping is null || _mapping.Use(MappingPath.Of(path.Segments.ToArray()), consumer)
                .Bindings.Single().Descriptor.Codec is null);

    public static BsonDocument EnumOrderExpression(string value, Type enumType)
        => new("$switch", new BsonDocument
        {
            ["branches"] = new BsonArray(EnumStorageEncoding.OrderedValues(enumType).Select(pair => new BsonDocument
            {
                ["case"] = new BsonDocument("$eq", new BsonArray { value, new BsonDocument("$literal", pair.Key) }),
                ["then"] = new BsonDecimal128(pair.Value)
            })),
            ["default"] = BsonNull.Value
        });

    private static FilterDefinition<BsonDocument> Identity(MappedRecord record)
    {
        var filters = record.Values.Select(value => Builders<BsonDocument>.Filter.Eq(
            MongoValues.Path(value.Path),
            MongoValues.FromNeutral(value.Value)));
        return Builders<BsonDocument>.Filter.And(filters);
    }

    internal static string StoredName(string member) => Stored(member);

    private static string Stored(string member) => JsonNamingPolicy.CamelCase.ConvertName(member);

    private static string LegacyIndexName(string value) =>
        string.IsNullOrEmpty(value) || char.IsLower(value[0])
            ? value
            : char.ToLowerInvariant(value[0]) + value[1..];

    internal BsonValue EncodeValue(object? value) => ToBson(value);

    private BsonValue ToBson(object? value)
    {
        switch (value)
        {
            case null:
                return BsonNull.Value;
            case BsonValue bson:
                return bson;
            case string text:
                return new BsonString(text);
            case char character:
                return new BsonString(character.ToString());
            case bool flag:
                return new BsonBoolean(flag);
            case byte number:
                return new BsonInt32(number);
            case sbyte number:
                return new BsonInt32(number);
            case short number:
                return new BsonInt32(number);
            case ushort number:
                return new BsonInt32(number);
            case int number:
                return new BsonInt32(number);
            case uint number when number <= int.MaxValue:
                return new BsonInt32((int)number);
            case uint number:
                return new BsonInt64(number);
            case long number:
                return new BsonInt64(number);
            case ulong number when number <= long.MaxValue:
                return new BsonInt64((long)number);
            case ulong number:
                return new BsonString(number.ToString(CultureInfo.InvariantCulture));
            case float number:
                return new BsonDouble(number);
            case double number:
                return new BsonDouble(number);
            case decimal number:
                return new BsonDecimal128(number);
            case DateTimeOffset dto:
                return new BsonDateTime(dto.UtcDateTime);
            case DateTime dt:
                return new BsonDateTime(dt.ToUniversalTime());
            case DateOnly dateOnly:
                return new BsonString(ComparableScalarEncoding.Format(dateOnly));
            case TimeOnly timeOnly:
                return new BsonString(ComparableScalarEncoding.Format(timeOnly));
            case TimeSpan timeSpan:
                return new BsonInt64(timeSpan.Ticks);
            case Guid guid:
                return new BsonString(guid.ToString("D"));
            case Uri uri:
                return new BsonString(uri.OriginalString);
            case byte[] bytes:
                return new BsonBinaryData(bytes);
            case Enum enumeration:
                return new BsonString(EnumStorageEncoding.Format(enumeration));
            case JsonNode node:
                return MongoValues.FromJsonNode(node);
            case JsonElement element:
                return MongoValues.FromJsonElement(element);
        }

        var runtimeType = value.GetType();
        var typeInfo = _writeMetadata.GetTypeInfo(runtimeType);

        if (typeInfo.Kind == JsonTypeInfoKind.Object)
        {
            var doc = new BsonDocument();
            var isPoly = EntityDescriptor.TryFor(runtimeType, out var descriptor) &&
                         (descriptor.IsVariant || EntityTypeCatalog.HasVariants(descriptor.RootType));
            if (isPoly)
                doc[EntityFamilyStorage.TypeField] = new BsonString(EntityTypeCatalog.TypeId(runtimeType));

            foreach (var prop in typeInfo.Properties)
            {
                if (prop.Get is null) continue;
                if (prop.IsExtensionData)
                {
                    MergeExtensionData(doc, prop.Get(value));
                    continue;
                }

                if (isPoly && string.Equals(prop.Name, EntityFamilyStorage.TypeField, StringComparison.OrdinalIgnoreCase))
                    continue;

                var propValue = prop.Get(value);
                if (prop.ShouldSerialize is not null && !prop.ShouldSerialize(value, propValue))
                    continue;

                if (prop.CustomConverter is not null)
                {
                    var node = propValue is null
                        ? null
                        : JsonSerializer.SerializeToNode(propValue, prop.PropertyType, _writeMetadata);
                    doc[prop.Name] = MongoValues.FromJsonNode(node);
                }
                else
                {
                    doc[prop.Name] = ToBson(propValue);
                }
            }

            return doc;
        }

        if (typeInfo.Kind == JsonTypeInfoKind.None && typeInfo.Converter is not null)
            return MongoValues.FromJsonNode(JsonSerializer.SerializeToNode(value, runtimeType, _writeMetadata));

        if (typeInfo.Kind == JsonTypeInfoKind.Dictionary || value is IDictionary)
        {
            if (value is IDictionary dict)
            {
                var doc = new BsonDocument();
                foreach (DictionaryEntry entry in dict)
                    doc[DictionaryKey(entry.Key)] = ToBson(entry.Value);
                return doc;
            }
            return MongoValues.FromJsonNode(JsonSerializer.SerializeToNode(value, runtimeType, _writeMetadata));
        }

        if (typeInfo.Kind == JsonTypeInfoKind.Enumerable || value is IEnumerable)
        {
            var array = new BsonArray();
            foreach (var item in (IEnumerable)value)
                array.Add(ToBson(item));
            return array;
        }

        return MongoValues.FromJsonNode(JsonSerializer.SerializeToNode(value, runtimeType, _writeMetadata));
    }

    private void MergeExtensionData(BsonDocument doc, object? ext)
    {
        if (ext is null) return;
        switch (ext)
        {
            case JsonObject jsonObj:
                foreach (var kvp in jsonObj)
                    doc[kvp.Key] = MongoValues.FromJsonNode(kvp.Value);
                break;
            case IDictionary dict:
                foreach (DictionaryEntry entry in dict)
                    doc[DictionaryKey(entry.Key)] = ToBson(entry.Value);
                break;
            case IEnumerable<KeyValuePair<string, JsonElement>> jePairs:
                foreach (var kvp in jePairs)
                    doc[kvp.Key] = MongoValues.FromJsonElement(kvp.Value);
                break;
            case IEnumerable<KeyValuePair<string, object?>> objPairs:
                foreach (var kvp in objPairs)
                    doc[kvp.Key] = ToBson(kvp.Value);
                break;
        }
    }

    private static string DictionaryKey(object key) => key switch
    {
        string text => text,
        Enum enumeration => EnumStorageEncoding.Format(enumeration),
        Guid guid => guid.ToString("D"),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? "",
        _ => key.ToString() ?? ""
    };
}
