using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Amazon.DynamoDBv2.Model;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Scope;
using Koan.Data.Connector.DynamoDb.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.DynamoDb.Runtime;

/// <summary>
/// The Entity as one DynamoDB item: <c>id</c> (S, partition key) carries the identity in a lossless invariant
/// string form, <c>doc</c> (S) carries the whole Entity serialized through the framework's canonical document
/// path (the CouchDB exemplar's: camelCase, store-authoritative <c>Replace</c> hydration, the DATA-0100 temporal
/// encodings, Entity-family polymorphism, and framework-managed discriminators injected as top-level fields),
/// and <c>rev</c> (S) is a fresh fence token per write, so guarded writes are compare-and-set on the store.
/// No SDK object-persistence or document model is involved: the item is built from plain
/// <see cref="AttributeValue"/> strings, which keeps the path reflection-free for NativeAOT.
/// </summary>
internal sealed class DynamoDbEntityPlan<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private readonly JsonSerializerOptions _json;
    private readonly IReadOnlyList<DataScopeField> _scopeFields;

    public DynamoDbEntityPlan(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var scope = services.GetRequiredService<DataScopePlan>().For(typeof(TEntity));
        _scopeFields = scope.Fields;

        var options = ComparableScalarEncoding.Apply(new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DictionaryKeyPolicy = null,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            PreferredObjectCreationHandling = JsonObjectCreationHandling.Replace,
            AllowOutOfOrderMetadataProperties = true,
        }, scope.Fields);
        options.MakeReadOnly(populateMissingResolver: true);
        _json = options;
    }

    public void DemandNoMappingPlan(MappingPlan? mapping, string source)
    {
        if (mapping is null) return;
        throw new MappingCompilationException(source, typeof(TEntity),
            "This DynamoDB adapter does not honor explicit mapping plans yet: an explicit map would have to keep " +
            "framework-managed row fields isolated inside a mapped item. Use the default entity mapping on this store.");
    }

    /// <summary>The identity as the item's partition key, in a lossless invariant form.</summary>
    public string Identity(TKey id)
    {
        ArgumentNullException.ThrowIfNull(id);
        var key = id switch
        {
            string text => text,
            Guid guid => guid.ToString("D"),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => id.ToString()
        };
        if (string.IsNullOrEmpty(key))
            throw new ArgumentException("A DynamoDB partition key cannot be empty.", nameof(id));
        return key;
    }

    /// <summary>The complete item for one Entity, with a new fence token.</summary>
    public Dictionary<string, AttributeValue> Item(TEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var document = JsonSerializer.SerializeToNode(entity, entity.GetType(), _json) as JsonObject
            ?? throw new InvalidDataException(
                $"DynamoDB serialization of '{typeof(TEntity).FullName}' did not produce a JSON object.");
        ManagedFieldJsonInjector.InjectManaged(document, ManagedFieldWriteScope.Effective, _json);
        return new Dictionary<string, AttributeValue>(StringComparer.Ordinal)
        {
            [Constants.Storage.Identity] = new AttributeValue { S = Identity(entity.Id) },
            [Constants.Storage.Document] = new AttributeValue { S = document.ToJsonString() },
            [Constants.Storage.Revision] = new AttributeValue { S = Guid.CreateVersion7().ToString("N") }
        };
    }

    /// <summary>
    /// Hydrates one stored item. An item without a <c>doc</c> attribute was not written by Koan; it is refused by
    /// name rather than materialized as an empty Entity.
    /// </summary>
    public DynamoDbRecord<TEntity> Read(Dictionary<string, AttributeValue> item, string table)
    {
        var identity = DynamoDbItems.IdentityOf(item, table);
        if (!item.TryGetValue(Constants.Storage.Document, out var attribute) || attribute.S is not { Length: > 0 } json)
            throw new InvalidDataException(
                $"DynamoDB item '{table}/{identity}' carries no '{Constants.Storage.Document}' document attribute; " +
                "it was not written by Koan and cannot be materialized as an Entity.");

        var document = JsonNode.Parse(json) as JsonObject
            ?? throw new InvalidDataException($"DynamoDB item '{table}/{identity}' document is not a JSON object.");
        var managed = ManagedFieldJsonInjector.ExtractManaged(document, typeof(TEntity), _scopeFields, _json);
        var entity = (TEntity)EntityJsonSerialization.Materialize(document, typeof(TEntity), _json);
        return new DynamoDbRecord<TEntity>(entity, managed, identity, DynamoDbItems.RevisionOf(item));
    }
}
