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
using Koan.Data.Core;
using Koan.Data.Core.Optimization;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Scope;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Koan.Data.Core.Model;

namespace Koan.Data.Connector.Mongo.Runtime;

internal sealed class MongoEntityPlan<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    // The naming policy the serializer names document fields with. Query, sort and order paths resolve each segment
    // through it, so a filter addresses the field the document actually holds: STJ CamelCase lower-cases a whole
    // leading capital run, so ISBN is stored as "isbn" and IPAddress as "ipAddress", not "iSBN" and "iPAddress" (NK-029).
    private readonly MappingPlan? _mapping;
    private readonly JsonSerializerOptions _json;
    private readonly JsonSerializerOptions _writeMetadata;
    private readonly string _identityJsonName;

    public MongoEntityPlan(
        IServiceProvider services,
        string source,
        MappingPlan? mapping,
        Action<JsonSerializerOptions>? configureJson = null)
    {
        _mapping = mapping;
        Optimization = EntityDescriptor.For(typeof(TEntity)).StorageOptimization;
        IdentityName = EntityDescriptor.For(typeof(TEntity)).Identity.Name;
        var scope = services.GetRequiredService<DataScopePlan>().For(typeof(TEntity));
        if (mapping is not null &&
            (scope.HasLogicalFields || ManagedFieldRegistry.ForType(typeof(TEntity)).Count != 0))
            throw new MappingCompilationException(source, typeof(TEntity),
                "Explicit MongoDB maps cannot preserve framework-managed row fields. Use a managed map or a separate source/container axis.");

        ScopeFields = scope.Fields.Select(static field => field.StorageName).ToArray();
        _identityJsonName = Stored(IdentityName);

        JsonSerializerOptions CreateJsonOptions()
        {
            var options = ComparableScalarEncoding.Apply(new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                DictionaryKeyPolicy = null,
                PropertyNameCaseInsensitive = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.Never,
                PreferredObjectCreationHandling = JsonObjectCreationHandling.Replace,
                AllowOutOfOrderMetadataProperties = true,
            }, scope.Fields);
            configureJson?.Invoke(options);
            return options;
        }

        var readOptions = CreateJsonOptions();
        readOptions.MakeReadOnly(populateMissingResolver: true);
        _json = readOptions;

        var writeMetadata = CreateJsonOptions();
        for (var i = writeMetadata.Converters.Count - 1; i >= 0; i--)
        {
            if (writeMetadata.Converters[i] is EntityPolymorphicConverterFactory)
                writeMetadata.Converters.RemoveAt(i);
        }
        writeMetadata.MakeReadOnly(populateMissingResolver: true);
        _writeMetadata = writeMetadata;
    }

    public StorageOptimizationInfo Optimization { get; }

    /// <summary>
    /// The managed fields that scope this entity's rows (the tenant), in order, as stored in each document. A unique
    /// index leads with them (DATA-0150). Empty when the host has no row-scoped segmentation for the entity.
    /// </summary>
    public IReadOnlyList<string> ScopeFields { get; }
    public string IdentityName { get; }
    public bool IsMapped => _mapping is not null;
    public MappingPlan? Mapping => _mapping;
    public StorageAddress? MappedContainer => _mapping?.Container;

    public BsonDocument Write(TEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (_mapping is not null)
        {
            var mappedDocument = new BsonDocument();
            foreach (var value in _mapping.Write(entity).Values)
                MongoValues.Set(mappedDocument, value.Path, MongoValues.FromNeutral(value.Value));
            return mappedDocument;
        }

        // Build BsonDocument directly from STJ JsonTypeInfo metadata so DateTimeOffset, decimal, byte[], and TimeSpan
        // retain their native BSON types instead of being flattened through a JSON string round-trip.
        var document = ToBson(entity) as BsonDocument
            ?? throw new InvalidDataException($"MongoDB serialization of '{typeof(TEntity).FullName}' did not produce an object.");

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

    public TEntity Read(BsonDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (_mapping is not null)
        {
            var values = new List<MappedValue>(_mapping.Bindings.Count);
            foreach (var binding in _mapping.Bindings)
                if (MongoValues.TryGet(document, binding.PhysicalPath, out var value))
                    values.Add(new MappedValue(
                        binding.Id,
                        binding.PhysicalPath,
                        binding.Shape,
                        MongoValues.ToNeutral(value)));
            return _mapping.Hydrate<TEntity>(values);
        }

        var payload = MongoValues.ToJsonNode(document) as JsonObject
            ?? throw new InvalidDataException($"MongoDB returned an empty document for '{typeof(TEntity).FullName}'.");
        if (payload.TryGetPropertyValue(Infrastructure.Constants.Storage.Identity, out var identity))
        {
            payload.Remove(Infrastructure.Constants.Storage.Identity);
            payload[_identityJsonName] = identity;
        }
        return (TEntity)EntityJsonSerialization.Materialize(payload, typeof(TEntity), _json);
    }

    public FilterDefinition<BsonDocument> Identity(TKey id)
    {
        if (_mapping is null)
            return Builders<BsonDocument>.Filter.Eq(
                Infrastructure.Constants.Storage.Identity,
                MongoValues.FromNeutral(id));
        return Identity(_mapping.WriteIdentity(id));
    }

    public FilterDefinition<BsonDocument> Identity(TEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (_mapping is null) return Identity(entity.Id);
        var values = _mapping.Identity.Parts.Select(part =>
        {
            var binding = _mapping.Bindings.Single(candidate => candidate.Id == part.Id);
            return new MappedValue(binding.Id, binding.PhysicalPath, binding.Shape, binding.Encode(binding.Read(entity)));
        });
        return Identity(new MappedRecord(values, new MappingReceipt(
            _mapping.Id,
            MappingConsumer.Filter,
            _mapping.Identity.Parts.Select(static part => part.Id))));
    }

    public FilterDefinition<BsonDocument> WriteGuard()
    {
        var guard = ManagedFieldWriteScope.Current;
        if (guard is null || guard.Count == 0) return FilterDefinition<BsonDocument>.Empty;
        var filters = guard.Select(value => Builders<BsonDocument>.Filter.Eq(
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

    /// <summary>
    /// The index key spelling Koan used before index keys followed the serializer (lower-casing only the first letter),
    /// or <see langword="null"/> when it equals the stored spelling or this plan is mapped. Used only to recognize
    /// indexes an older version created, so a corrective message can name them (DATA-0145).
    /// </summary>
    public string? LegacyIndexField(FieldPath path)
    {
        if (_mapping is not null) return null;
        if (path.Segments.Count == 1 && string.Equals(path.Leaf, IdentityName, StringComparison.Ordinal)) return null;
        var legacy = string.Join('.', path.Segments.Select(LegacyIndexName));
        return string.Equals(legacy, string.Join('.', path.Segments.Select(Stored)), StringComparison.Ordinal) ? null : legacy;
    }

    /// <summary>
    /// The aggregation expression an order key reaches for when its path runs through a collection.
    ///
    /// <para><c>-Sightings.LastChangedAt</c> orders widgets by their latest sighting, which is an aggregate
    /// over a nested array rather than a field. <c>find</c> cannot sort by one, but the aggregation language
    /// states it plainly — <c>$max</c> over a <c>$map</c> of the array — so MongoDB orders and pages the query
    /// itself instead of returning the whole collection for the framework to sort.</para>
    ///
    /// <para>An absent or empty array maps to nothing and aggregates to null, and BSON sorts null before every
    /// value, so a widget with no sightings lands first ascending and last descending — where the framework's
    /// own sorter puts it.</para>
    ///
    /// <para>Returns <see langword="null"/> where this plan cannot express the key: an explicit map may bind
    /// one logical path across several physical ones, a second collection inside the path would need an
    /// aggregate of aggregates, and positional First/Last depend on an element order a document store does not
    /// promise.</para>
    /// </summary>
    public BsonDocument? CollectionOrderExpression(MemberPath path, SortAggregation aggregation)
    {
        ArgumentNullException.ThrowIfNull(path);
        var accumulator = aggregation switch
        {
            // None over a collection leaf means what it means to the in-memory sorter: take the maximum.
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
        if (_mapping is not null)
        {
            var binding = _mapping.Use(MappingPath.Of(path.Segments.ToArray()), MappingConsumer.Filter)
                .Bindings.Single();
            if (!resolved.TargetsCollection) converted = binding.Encode(converted);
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

    /// <summary>The field name the serializer writes for a CLR member name.</summary>
    internal static string StoredName(string member) => Stored(member);

    private static string Stored(string member) => JsonNamingPolicy.CamelCase.ConvertName(member);

    /// <summary>The first-letter-only spelling index keys had before DATA-0145; kept to recognize them.</summary>
    private static string LegacyIndexName(string value) =>
        string.IsNullOrEmpty(value) || char.IsLower(value[0])
            ? value
            : char.ToLowerInvariant(value[0]) + value[1..];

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

        // Dogfood #12: a type that has a resolved JsonConverter (via [JsonConverter], base type, or
        // JsonSerializerOptions.Converters) has said how it is written, and STJ reports it as no structural kind.
        // A dictionary or a collection with a resolved converter must not be walked member by member below, which
        // would store the shape the converter exists to replace.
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
