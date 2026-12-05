using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Koan.Core.Naming;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.DynamoDb.Infrastructure;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Scope;
using Koan.Data.Core.Stores;

namespace Koan.Data.Connector.DynamoDb.Runtime;

internal static class DynamoDbDocumentSerialization
{
    internal static readonly JsonSerializerOptions Options =
        EntityJsonSerialization.CreateOptions(ComparableScalarEncoding.JsonConverters());
}

/// <summary>Table-name composition helpers shared with the DynamoDB store and unit tests.</summary>
internal static class DynamoDbStore
{
    private const int TableHashHexChars = Constants.Storage.TableHashBytes * 2;

    public static string TableName(ContainerName container, string prefix)
        => TableName(container.Value, prefix);

    public static string TableName(string container, string prefix)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(prefix);

        var canonical = $"{prefix.Length}:{prefix}\0{container.Length}:{container}";
        var hash = IdentifierComposer.Hash(canonical, TableHashHexChars);

        var p = Sanitize(prefix, Constants.Storage.PrefixSegmentLength);
        var c = Sanitize(container, Constants.Storage.ContainerSegmentLength);
        var separator = Constants.Storage.TableSegmentSeparator;
        var stem = (p.Length, c.Length) switch
        {
            (> 0, > 0) => $"{p}{separator}{c}",
            (> 0, 0) => p,
            (0, > 0) => c,
            _ => Constants.Storage.EmptyStemMarker
        };

        var maxStem = Constants.Storage.MaximumTableName - 1 - TableHashHexChars;
        stem = IdentifierComposer.TrimToBytes(stem, maxStem).TrimEnd(separator);
        if (stem.Length == 0) stem = Constants.Storage.EmptyStemMarker;
        return $"{stem}{separator}{hash}";
    }

    public static bool IsLegalTableName(string table) =>
        table.Length is >= Constants.Storage.MinimumTableName and <= Constants.Storage.MaximumTableName &&
        table.All(IsLegalCharacter);

    private static bool IsLegalCharacter(char ch) =>
        char.IsAsciiLetterOrDigit(ch) || Constants.Storage.TableNameAllowedPunctuation.Contains(ch);

    private static string Sanitize(string value, int maxLength)
    {
        if (value.Length == 0) return string.Empty;
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
            builder.Append(IsLegalCharacter(ch) ? ch : Constants.Storage.TableSegmentSeparator);
        var trimmed = builder.ToString().Trim(Constants.Storage.TableSegmentSeparator);
        if (trimmed.Length > maxLength)
            trimmed = trimmed[..maxLength].TrimEnd(Constants.Storage.TableSegmentSeparator);
        return trimmed;
    }
}

/// <summary>DynamoDB key-value store implemented directly over the five record primitives.</summary>
internal sealed class DynamoDbStore<TEntity, TKey>(
    DynamoDbRoute route,
    DynamoDbClients clients,
    DataScopePlan scope,
    TimeProvider time)
    : IDataStore<TEntity, TKey>,
      IBulkRead<TEntity, TKey>,
      IBulkWrite<TEntity, TKey>,
      IBulkRemove<TKey>,
      IInsertOnly<TEntity, TKey>,
      IRevisionedWrite<TEntity, TKey>,
      IDataTargetLifecycle
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private static readonly EntityDescriptor Descriptor = EntityDescriptor.For(typeof(TEntity));
    private readonly IReadOnlyList<DataScopeField> _scopeFields = scope.For(Descriptor.RootType).Fields;
    private readonly bool _provisionConsent =
        ParseConsent(route.Policy.Settings, "AllowProductionProvisioning")
        || ParseConsent(route.Policy.Settings, "AllowProductionDdl");

    public int? MaxKeys => Constants.Limits.BatchGetKeys;
    public int? MaxItems => Constants.Limits.BatchWriteItems;
    bool IBulkWrite<TEntity, TKey>.ReportsItemOutcomes => true;
    bool IBulkRemove<TKey>.ReportsItemOutcomes => true;
    bool IDataTargetLifecycle.ProvisionConsent => _provisionConsent;

    public DataLifecycleSteps? VariantLifecycle(ContainerName container)
        => DynamoDbTables.Lifecycle(() => Client, TableName(container), time);

    private IAmazonDynamoDB Client => clients.Get(route);

    private string TableName(ContainerName container)
        => DynamoDbStore.TableName(container, route.TablePrefix);

    public async Task<StoredRecord<TEntity>?> Read(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
    {
        var table = TableName(container);
        var response = await Client.GetItemAsync(new GetItemRequest
        {
            TableName = table,
            Key = DynamoDbItems.Key(KeyText(key)),
            ConsistentRead = true
        }, ct).ConfigureAwait(false);

        return response.IsItemSet && response.Item is { Count: > 0 }
            ? Deserialize(response.Item, table)
            : null;
    }

    public async Task<IReadOnlyList<StoredRecord<TEntity>?>> ReadMany(
        IReadOnlyList<RecordKey<TKey>> keys,
        ContainerName container,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (keys.Count == 0) return [];
        var table = TableName(container);
        var keyTexts = new string[keys.Count];
        for (var i = 0; i < keys.Count; i++) keyTexts[i] = KeyText(keys[i]);

        var found = await DynamoDbBatching.Get(Client, table, keyTexts, keysOnly: false, time, ct).ConfigureAwait(false);
        var results = new StoredRecord<TEntity>?[keys.Count];
        for (var i = 0; i < keys.Count; i++)
            results[i] = found.TryGetValue(keyTexts[i], out var item) ? Deserialize(item, table) : null;
        return results;
    }

    public async Task Write(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
    {
        DemandWrite("upsert DynamoDB entity");
        var table = TableName(container);
        await Client.PutItemAsync(new PutItemRequest
        {
            TableName = table,
            Item = BuildItem(key, record)
        }, ct).ConfigureAwait(false);
    }

    public async Task WriteMany(
        IReadOnlyList<(RecordKey<TKey> Key, StoredRecord<TEntity> Record)> records,
        ContainerName container,
        CancellationToken ct)
    {
        DemandWrite("bulk upsert DynamoDB entities");
        if (records.Count == 0) return;
        var table = TableName(container);
        var unique = DynamoDbBatching.LastWins(records, static pair => KeyText(pair.Key));
        var requests = new WriteRequest[unique.Count];
        for (var i = 0; i < unique.Count; i++)
            requests[i] = new WriteRequest { PutRequest = new PutRequest { Item = BuildItem(unique[i].Key, unique[i].Record) } };

        await DynamoDbBatching.Write(Client, table, requests, time, ct).ConfigureAwait(false);
    }

    public async Task<bool> Remove(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
    {
        DemandWrite("delete DynamoDB entity");
        var table = TableName(container);
        var response = await Client.DeleteItemAsync(new DeleteItemRequest
        {
            TableName = table,
            Key = DynamoDbItems.Key(KeyText(key)),
            ReturnValues = ReturnValue.ALL_OLD
        }, ct).ConfigureAwait(false);
        return response.Attributes is { Count: > 0 };
    }

    public async Task<int> RemoveMany(IReadOnlyList<RecordKey<TKey>> keys, ContainerName container, CancellationToken ct)
    {
        DemandWrite("bulk delete DynamoDB entities");
        if (keys.Count == 0) return 0;
        var table = TableName(container);
        var distinct = keys.Select(KeyText).Distinct(StringComparer.Ordinal).ToArray();
        var existing = await DynamoDbBatching.Get(Client, table, distinct, keysOnly: true, time, ct).ConfigureAwait(false);
        if (existing.Count == 0) return 0;

        var requests = existing.Keys
            .Select(static identity => new WriteRequest { DeleteRequest = new DeleteRequest { Key = DynamoDbItems.Key(identity) } })
            .ToArray();
        await DynamoDbBatching.Write(Client, table, requests, time, ct).ConfigureAwait(false);
        return requests.Length;
    }

    public async Task<bool> Insert(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
    {
        DemandWrite("insert DynamoDB entity");
        var table = TableName(container);
        try
        {
            await Client.PutItemAsync(new PutItemRequest
            {
                TableName = table,
                Item = BuildItem(key, record),
                ConditionExpression = $"attribute_not_exists({Constants.Storage.IdentityName})",
                ExpressionAttributeNames = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [Constants.Storage.IdentityName] = Constants.Storage.Identity
                }
            }, ct).ConfigureAwait(false);
            return true;
        }
        catch (ConditionalCheckFailedException)
        {
            return false;
        }
    }

    public async Task<RevisionedRecord<TEntity>?> ReadWithRevision(
        RecordKey<TKey> key,
        ContainerName container,
        CancellationToken ct = default)
    {
        var table = TableName(container);
        var response = await Client.GetItemAsync(new GetItemRequest
        {
            TableName = table,
            Key = DynamoDbItems.Key(KeyText(key)),
            ConsistentRead = true
        }, ct).ConfigureAwait(false);

        if (!response.IsItemSet || response.Item is not { Count: > 0 }) return null;
        return new RevisionedRecord<TEntity>(
            Deserialize(response.Item, table),
            DynamoDbItems.RevisionOf(response.Item) ?? string.Empty);
    }

    public async Task<bool> ReplaceIfRevision(
        RecordKey<TKey> key,
        StoredRecord<TEntity> record,
        string expectedRevision,
        ContainerName container,
        CancellationToken ct = default)
    {
        DemandWrite("conditionally replace DynamoDB entity");
        var table = TableName(container);
        var (expression, names, values) = DynamoDbItems.RevisionCondition(expectedRevision);
        try
        {
            await Client.PutItemAsync(new PutItemRequest
            {
                TableName = table,
                Item = BuildItem(key, record),
                ConditionExpression = expression,
                ExpressionAttributeNames = names,
                ExpressionAttributeValues = values
            }, ct).ConfigureAwait(false);
            return true;
        }
        catch (ConditionalCheckFailedException)
        {
            return false;
        }
    }

    public async Task<bool> RemoveIfRevision(
        RecordKey<TKey> key,
        string expectedRevision,
        ContainerName container,
        CancellationToken ct = default)
    {
        DemandWrite("conditionally delete DynamoDB entity");
        var table = TableName(container);
        var (expression, names, values) = DynamoDbItems.RevisionCondition(expectedRevision);
        try
        {
            await Client.DeleteItemAsync(new DeleteItemRequest
            {
                TableName = table,
                Key = DynamoDbItems.Key(KeyText(key)),
                ConditionExpression = expression,
                ExpressionAttributeNames = names,
                ExpressionAttributeValues = values
            }, ct).ConfigureAwait(false);
            return true;
        }
        catch (ConditionalCheckFailedException)
        {
            return false;
        }
    }

    public async IAsyncEnumerable<StoredRecord<TEntity>> Scan(
        Koan.Data.Abstractions.Stores.ScanRequest request,
        ContainerName container,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var table = TableName(container);
        var scanned = 0;
        var useKeysOnlyProjection = request.KeysOnly && SupportsKeyOnlyStub();
        Dictionary<string, AttributeValue>? startKey = null;

        do
        {
            ct.ThrowIfCancellationRequested();
            var scanRequest = new Amazon.DynamoDBv2.Model.ScanRequest
            {
                TableName = table,
                ConsistentRead = true,
                ExclusiveStartKey = startKey
            };

            if (useKeysOnlyProjection)
            {
                scanRequest.ProjectionExpression = Constants.Storage.IdentityName;
                scanRequest.ExpressionAttributeNames = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [Constants.Storage.IdentityName] = Constants.Storage.Identity
                };
            }

            if (request.BatchSize is > 0) scanRequest.Limit = request.BatchSize.Value;

            var page = await Client.ScanAsync(scanRequest, ct).ConfigureAwait(false);
            if (page.Items is not null)
            {
                foreach (var item in page.Items)
                {
                    ct.ThrowIfCancellationRequested();
                    if (++scanned > route.MaxScanItems) throw ScanBoundExceeded(table);
                    if (useKeysOnlyProjection)
                    {
                        var identity = DynamoDbItems.IdentityOf(item, table);
                        var entity = (TEntity)RuntimeHelpers.GetUninitializedObject(typeof(TEntity));
                        Descriptor.Identity.Set(entity, ParseKey(identity));
                        yield return new StoredRecord<TEntity>(entity, null);
                    }
                    else
                    {
                        yield return Deserialize(item, table);
                    }
                }
            }

            startKey = page.LastEvaluatedKey is { Count: > 0 } next ? next : null;
        }
        while (startKey is not null);
    }

    public async Task<long?> Clear(ContainerName container, CancellationToken ct)
    {
        DemandWrite("clear DynamoDB table");
        var table = TableName(container);
        var identities = new List<string>();
        Dictionary<string, AttributeValue>? startKey = null;

        do
        {
            ct.ThrowIfCancellationRequested();
            var page = await Client.ScanAsync(new Amazon.DynamoDBv2.Model.ScanRequest
            {
                TableName = table,
                ConsistentRead = true,
                ExclusiveStartKey = startKey,
                ProjectionExpression = Constants.Storage.IdentityName,
                ExpressionAttributeNames = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [Constants.Storage.IdentityName] = Constants.Storage.Identity
                }
            }, ct).ConfigureAwait(false);

            if (page.Items is not null)
            {
                foreach (var item in page.Items)
                    identities.Add(DynamoDbItems.IdentityOf(item, table));
            }

            startKey = page.LastEvaluatedKey is { Count: > 0 } next ? next : null;
        }
        while (startKey is not null);

        if (identities.Count == 0) return 0;

        long removed = 0;
        foreach (var chunk in Koan.Data.Core.Stores.DataBatching.Chunk(identities, Constants.Limits.BatchWriteItems))
        {
            var requests = Array.ConvertAll(
                chunk,
                static identity => new WriteRequest { DeleteRequest = new DeleteRequest { Key = DynamoDbItems.Key(identity) } });
            await DynamoDbBatching.Write(Client, table, requests, time, ct).ConfigureAwait(false);
            removed += requests.Length;
        }

        return removed;
    }

    private Dictionary<string, AttributeValue> BuildItem(RecordKey<TKey> key, StoredRecord<TEntity> record)
    {
        var json = StoredDocumentWriter.WriteJson(record, DynamoDbDocumentSerialization.Options);
        return new Dictionary<string, AttributeValue>(StringComparer.Ordinal)
        {
            [Constants.Storage.Identity] = new AttributeValue { S = KeyText(key) },
            [Constants.Storage.Document] = new AttributeValue { S = json },
            [Constants.Storage.Revision] = new AttributeValue { S = Guid.CreateVersion7().ToString("N") }
        };
    }

    private StoredRecord<TEntity> Deserialize(Dictionary<string, AttributeValue> item, string table)
    {
        var identity = DynamoDbItems.IdentityOf(item, table);
        if (!item.TryGetValue(Constants.Storage.Document, out var attribute) || attribute.S is not { Length: > 0 } json)
        {
            throw new InvalidDataException(
                $"DynamoDB item '{table}/{identity}' carries no '{Constants.Storage.Document}' document attribute; " +
                "it was not written by Koan and cannot be materialized as an Entity.");
        }

        return StoredDocumentWriter.Read<TEntity>(json, _scopeFields, DynamoDbDocumentSerialization.Options);
    }

    private static bool SupportsKeyOnlyStub() =>
        typeof(TKey) == typeof(string) ||
        typeof(TKey) == typeof(Guid) ||
        typeof(TKey) == typeof(int) ||
        typeof(TKey) == typeof(long) ||
        typeof(TKey) == typeof(short) ||
        typeof(TKey) == typeof(byte) ||
        typeof(TKey) == typeof(uint) ||
        typeof(TKey) == typeof(ulong);

    private static TKey ParseKey(string raw)
    {
        if (typeof(TKey) == typeof(string)) return (TKey)(object)raw;
        if (typeof(TKey) == typeof(Guid)) return (TKey)(object)Guid.Parse(raw, CultureInfo.InvariantCulture);
        if (typeof(TKey) == typeof(int)) return (TKey)(object)int.Parse(raw, CultureInfo.InvariantCulture);
        if (typeof(TKey) == typeof(long)) return (TKey)(object)long.Parse(raw, CultureInfo.InvariantCulture);
        if (typeof(TKey) == typeof(short)) return (TKey)(object)short.Parse(raw, CultureInfo.InvariantCulture);
        if (typeof(TKey) == typeof(byte)) return (TKey)(object)byte.Parse(raw, CultureInfo.InvariantCulture);
        if (typeof(TKey) == typeof(uint)) return (TKey)(object)uint.Parse(raw, CultureInfo.InvariantCulture);
        if (typeof(TKey) == typeof(ulong)) return (TKey)(object)ulong.Parse(raw, CultureInfo.InvariantCulture);
        throw new NotSupportedException($"Key type '{typeof(TKey).FullName}' does not support key-only scan stub construction.");
    }

    private static string KeyText(RecordKey<TKey> key)
    {
        if (string.IsNullOrEmpty(key.Text))
            throw new ArgumentException("A DynamoDB partition key cannot be empty.", nameof(key));
        return key.Text;
    }

    private void DemandWrite(string operation) => route.Policy.Demand(DataOperationEffect.Write, operation);

    private static bool ParseConsent(IReadOnlyDictionary<string, string> settings, string key)
        => settings.TryGetValue(key, out var raw) && bool.TryParse(raw, out var allowed) && allowed;

    private InvalidOperationException ScanBoundExceeded(string table) => new(
        $"DynamoDB table '{table}' holds more than MaxScanItems={route.MaxScanItems} items, and this adapter " +
        "answers queries and counts by scanning the whole table. Use known-key access (Get/GetMany), raise " +
        $"{Constants.Configuration.Section}:MaxScanItems deliberately, or choose a query-oriented provider for this Entity.");
}
