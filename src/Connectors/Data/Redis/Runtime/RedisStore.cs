using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Scope;
using Koan.Data.Core.Stores;
using StackExchange.Redis;

namespace Koan.Data.Connector.Redis.Runtime;

internal static class RedisDocumentSerialization
{
    internal static readonly JsonSerializerOptions Options =
        EntityJsonSerialization.CreateOptions(ComparableScalarEncoding.JsonConverters());
}

/// <summary>Redis key-value store implemented directly over the five record primitives.</summary>
internal sealed class RedisStore<TEntity, TKey>(
    RedisRoute route,
    DataScopePlan scope,
    RedisMappingCodec<TEntity, TKey>? mapping,
    TimeProvider? time = null)
    : IDataStore<TEntity, TKey>,
      IBulkRead<TEntity, TKey>,
      IBulkWrite<TEntity, TKey>,
      IBulkRemove<TKey>,
      IInsertOnly<TEntity, TKey>,
      IRevisionedWrite<TEntity, TKey>,
      INativeExpiry<TEntity, TKey>,
      IFastClear
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private static readonly EntityDescriptor Descriptor = EntityDescriptor.For(typeof(TEntity));
    private readonly IReadOnlyList<DataScopeField> _scopeFields = scope.For(Descriptor.RootType).Fields;
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public int? MaxKeys => route.MaxBulkEntries;
    public int? MaxItems => route.MaxBulkEntries;

    public async Task<StoredRecord<TEntity>?> Read(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var set = ResolveSet(container);
        var value = await route.Data.StringGetAsync(set.Record(KeyText(key))).WaitAsync(ct).ConfigureAwait(false);
        return value.IsNull ? null : Deserialize(value!);
    }

    public async Task<IReadOnlyList<StoredRecord<TEntity>?>> ReadMany(
        IReadOnlyList<RecordKey<TKey>> keys,
        ContainerName container,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (keys.Count == 0) return [];
        var set = ResolveSet(container);
        var redisKeys = new RedisKey[keys.Count];
        for (var i = 0; i < keys.Count; i++) redisKeys[i] = set.Record(KeyText(keys[i]));
        var documents = await route.Data.StringGetAsync(redisKeys).WaitAsync(ct).ConfigureAwait(false);
        var results = new StoredRecord<TEntity>?[documents.Length];
        for (var i = 0; i < documents.Length; i++)
            results[i] = documents[i].IsNull ? null : Deserialize(documents[i]!);
        return results;
    }

    public Task Write(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
        => WriteCore(key, record, container, ResolveExpiry(record.ExpiresAt), ct);

    public Task WriteExpiring(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct = default)
        => WriteCore(key, record, container, ResolveExpiry(record.ExpiresAt), ct);

    public async Task WriteMany(
        IReadOnlyList<(RecordKey<TKey> Key, StoredRecord<TEntity> Record)> records,
        ContainerName container,
        CancellationToken ct)
    {
        DemandWrite("upsert Redis entities");
        if (records.Count == 0) return;

        if (mapping is not null)
        {
            foreach (var (key, record) in records)
            {
                ct.ThrowIfCancellationRequested();
                await Write(key, record, container, ct).ConfigureAwait(false);
            }
            return;
        }

        var set = ResolveSet(container);
        var tx = route.Data.CreateTransaction();
        var members = new List<RedisValue>(records.Count);
        foreach (var (key, record) in records)
        {
            ct.ThrowIfCancellationRequested();
            var redisKey = set.Record(KeyText(key));
            var expiry = ResolveExpiry(record.ExpiresAt);
            if (expiry == TimeSpan.Zero)
            {
                _ = tx.KeyDeleteAsync(redisKey);
                if (route.StorageLifecycle == StorageLifecycle.Managed)
                    _ = tx.SetRemoveAsync(set.Members, redisKey.ToString());
                continue;
            }

            _ = tx.StringSetAsync(redisKey, Encode(record), RedisExpiry(expiry));
            members.Add(redisKey.ToString());
        }

        if (route.StorageLifecycle == StorageLifecycle.Managed && members.Count > 0)
            _ = tx.SetAddAsync(set.Members, members.ToArray());
        if (!await tx.ExecuteAsync().WaitAsync(ct).ConfigureAwait(false))
            throw new InvalidOperationException("Redis rejected the bulk entity transaction.");
    }

    public async Task<bool> Remove(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
    {
        DemandWrite("delete Redis entity");
        var set = ResolveSet(container);
        var redisKey = set.Record(KeyText(key));
        if (route.StorageLifecycle != StorageLifecycle.Managed)
            return await route.Data.KeyDeleteAsync(redisKey).WaitAsync(ct).ConfigureAwait(false);

        var tx = route.Data.CreateTransaction();
        var removed = tx.KeyDeleteAsync(redisKey);
        _ = tx.SetRemoveAsync(set.Members, redisKey.ToString());
        if (!await tx.ExecuteAsync().WaitAsync(ct).ConfigureAwait(false)) return false;
        return await removed.ConfigureAwait(false);
    }

    public async Task<int> RemoveMany(IReadOnlyList<RecordKey<TKey>> keys, ContainerName container, CancellationToken ct)
    {
        DemandWrite("delete Redis entities");
        if (keys.Count == 0) return 0;
        var set = ResolveSet(container);
        var redisKeys = new RedisKey[keys.Count];
        for (var i = 0; i < keys.Count; i++) redisKeys[i] = set.Record(KeyText(keys[i]));
        if (route.StorageLifecycle != StorageLifecycle.Managed)
            return checked((int)await route.Data.KeyDeleteAsync(redisKeys).WaitAsync(ct).ConfigureAwait(false));

        var tx = route.Data.CreateTransaction();
        var removed = tx.KeyDeleteAsync(redisKeys);
        _ = tx.SetRemoveAsync(set.Members, Array.ConvertAll(redisKeys, static k => (RedisValue)k.ToString()));
        if (!await tx.ExecuteAsync().WaitAsync(ct).ConfigureAwait(false))
            throw new InvalidOperationException("Redis rejected the bulk delete transaction.");
        return checked((int)await removed.ConfigureAwait(false));
    }

    public async Task<bool> Insert(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
    {
        DemandWrite("insert Redis entity");
        var expiry = ResolveExpiry(record.ExpiresAt);
        if (expiry == TimeSpan.Zero) return false;
        var set = ResolveSet(container);
        var redisKey = set.Record(KeyText(key));
        var payload = mapping is null ? Encode(record) : mapping.Create(record.Entity).ToJsonString();
        var tx = route.Data.CreateTransaction();
        tx.AddCondition(Condition.KeyNotExists(redisKey));
        _ = tx.StringSetAsync(redisKey, payload, RedisExpiry(expiry));
        if (route.StorageLifecycle == StorageLifecycle.Managed)
            _ = tx.SetAddAsync(set.Members, redisKey.ToString());
        return await tx.ExecuteAsync().WaitAsync(ct).ConfigureAwait(false);
    }

    public async Task<RevisionedRecord<TEntity>?> ReadWithRevision(
        RecordKey<TKey> key,
        ContainerName container,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var set = ResolveSet(container);
        var current = await route.Data.StringGetAsync(set.Record(KeyText(key))).WaitAsync(ct).ConfigureAwait(false);
        return current.IsNull ? null : new RevisionedRecord<TEntity>(Deserialize(current!), (string)current!);
    }

    public async Task<bool> ReplaceIfRevision(
        RecordKey<TKey> key,
        StoredRecord<TEntity> record,
        string expectedRevision,
        ContainerName container,
        CancellationToken ct = default)
    {
        DemandWrite("conditionally replace Redis entity");
        var expiry = ResolveExpiry(record.ExpiresAt);
        if (expiry == TimeSpan.Zero)
            throw new NotSupportedException("Redis conditional replacement cannot perform an immediate-expiry deletion. Use a non-expiring or positive-lived replacement.");

        var set = ResolveSet(container);
        var redisKey = set.Record(KeyText(key));
        string payload;
        if (mapping is null)
        {
            payload = Encode(record);
        }
        else
        {
            var document = JsonNode.Parse(expectedRevision) as JsonObject
                ?? throw new JsonException("Redis record must be an object.");
            mapping.Apply(document, record.Entity, MappingWriteOperation.ConditionalWrite);
            payload = document.ToJsonString();
        }

        var tx = route.Data.CreateTransaction();
        tx.AddCondition(Condition.StringEqual(redisKey, expectedRevision));
        _ = tx.StringSetAsync(redisKey, payload, RedisExpiry(expiry));
        if (route.StorageLifecycle == StorageLifecycle.Managed)
            _ = tx.SetAddAsync(set.Members, redisKey.ToString());
        return await tx.ExecuteAsync().WaitAsync(ct).ConfigureAwait(false);
    }

    public async Task<bool> RemoveIfRevision(
        RecordKey<TKey> key,
        string expectedRevision,
        ContainerName container,
        CancellationToken ct = default)
    {
        DemandWrite("conditionally delete Redis entity");
        var set = ResolveSet(container);
        var redisKey = set.Record(KeyText(key));
        var tx = route.Data.CreateTransaction();
        tx.AddCondition(Condition.StringEqual(redisKey, expectedRevision));
        _ = tx.KeyDeleteAsync(redisKey);
        if (route.StorageLifecycle == StorageLifecycle.Managed)
            _ = tx.SetRemoveAsync(set.Members, redisKey.ToString());
        return await tx.ExecuteAsync().WaitAsync(ct).ConfigureAwait(false);
    }

    public async IAsyncEnumerable<StoredRecord<TEntity>> Scan(
        ScanRequest request,
        ContainerName container,
        [EnumeratorCancellation] CancellationToken ct)
    {
        DemandManagedSet("enumerate Redis entities");
        var set = ResolveSet(container);
        var db = route.Data;
        if (route.MaxQueryEntries is { } limit)
        {
            var cardinality = await db.SetLengthAsync(set.Members).WaitAsync(ct).ConfigureAwait(false);
            if (cardinality > limit) throw BoundExceeded(cardinality, limit);
        }

        var members = await db.SetMembersAsync(set.Members).WaitAsync(ct).ConfigureAwait(false);
        if (members.Length == 0) yield break;

        if (request.KeysOnly && mapping is null && _scopeFields.Count == 0 && TryBuildKeyOnlyStubs(members, set, out var stubs))
        {
            foreach (var stub in stubs)
            {
                ct.ThrowIfCancellationRequested();
                yield return stub;
            }
            yield break;
        }

        var chunkSize = Math.Clamp(request.BatchSize ?? route.MaxBulkEntries, 1, route.MaxBulkEntries);
        var stale = new List<RedisValue>();
        for (var offset = 0; offset < members.Length; offset += chunkSize)
        {
            ct.ThrowIfCancellationRequested();
            var count = Math.Min(chunkSize, members.Length - offset);
            var keys = new RedisKey[count];
            for (var i = 0; i < count; i++) keys[i] = (RedisKey)members[offset + i].ToString();
            var documents = await db.StringGetAsync(keys).WaitAsync(ct).ConfigureAwait(false);
            for (var i = 0; i < documents.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (documents[i].IsNull) stale.Add(members[offset + i]);
                else yield return Deserialize(documents[i]!);
            }
        }

        if (stale.Count > 0 && route.Access == DataSourceAccess.ReadWrite)
            await db.SetRemoveAsync(set.Members, stale.ToArray()).WaitAsync(ct).ConfigureAwait(false);
    }

    public Task<long?> Clear(ContainerName container, CancellationToken ct)
        => ClearCore(container, fastUnlink: false, ct);

    public Task<long?> ClearFast(ContainerName container, CancellationToken ct = default)
        => ClearCore(container, fastUnlink: true, ct);

    private async Task<long?> ClearCore(ContainerName container, bool fastUnlink, CancellationToken ct)
    {
        DemandWrite("clear Redis managed set");
        DemandManagedSet("clear Redis entities");
        var set = ResolveSet(container);
        var db = route.Data;
        var members = await db.SetMembersAsync(set.Members).WaitAsync(ct).ConfigureAwait(false);
        long removed = 0;
        var chunkSize = route.MaxBulkEntries;
        for (var offset = 0; offset < members.Length; offset += chunkSize)
        {
            ct.ThrowIfCancellationRequested();
            var count = Math.Min(chunkSize, members.Length - offset);
            if (fastUnlink)
            {
                var args = new object[count];
                for (var i = 0; i < count; i++) args[i] = (RedisKey)members[offset + i].ToString();
                removed += (long)await db.ExecuteAsync("UNLINK", args).WaitAsync(ct).ConfigureAwait(false);
            }
            else
            {
                var keys = new RedisKey[count];
                for (var i = 0; i < count; i++) keys[i] = (RedisKey)members[offset + i].ToString();
                removed += await db.KeyDeleteAsync(keys).WaitAsync(ct).ConfigureAwait(false);
            }
        }

        if (fastUnlink)
            _ = await db.ExecuteAsync("UNLINK", [set.Members]).WaitAsync(ct).ConfigureAwait(false);
        else
            await db.KeyDeleteAsync(set.Members).WaitAsync(ct).ConfigureAwait(false);

        return removed;
    }

    private async Task WriteCore(
        RecordKey<TKey> key,
        StoredRecord<TEntity> record,
        ContainerName container,
        TimeSpan? expiry,
        CancellationToken ct)
    {
        DemandWrite("upsert Redis entity");
        if (expiry == TimeSpan.Zero)
        {
            await Remove(key, container, ct).ConfigureAwait(false);
            return;
        }

        var set = ResolveSet(container);
        var redisKey = set.Record(KeyText(key));
        if (mapping is not null)
        {
            for (var attempt = 0; attempt < Infrastructure.Constants.MaximumConditionalAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                var current = await route.Data.StringGetAsync(redisKey).WaitAsync(ct).ConfigureAwait(false);
                var document = current.IsNull
                    ? mapping.Create(record.Entity)
                    : JsonNode.Parse((string)current!) as JsonObject ?? throw new JsonException("Redis record must be an object.");
                if (!current.IsNull) mapping.Apply(document, record.Entity, MappingWriteOperation.Update);
                var tx = route.Data.CreateTransaction();
                tx.AddCondition(current.IsNull ? Condition.KeyNotExists(redisKey) : Condition.StringEqual(redisKey, current));
                _ = tx.StringSetAsync(redisKey, document.ToJsonString(), RedisExpiry(expiry));
                if (route.StorageLifecycle == StorageLifecycle.Managed)
                    _ = tx.SetAddAsync(set.Members, redisKey.ToString());
                if (await tx.ExecuteAsync().WaitAsync(ct).ConfigureAwait(false)) return;
            }
            throw new InvalidOperationException($"Redis could not commit '{typeof(TEntity).Name}' after concurrent changes.");
        }

        var json = Encode(record);
        if (route.StorageLifecycle != StorageLifecycle.Managed)
        {
            await route.Data.StringSetAsync(redisKey, json, RedisExpiry(expiry), ValueCondition.Always)
                .WaitAsync(ct).ConfigureAwait(false);
            return;
        }

        var write = route.Data.CreateTransaction();
        _ = write.StringSetAsync(redisKey, json, RedisExpiry(expiry));
        _ = write.SetAddAsync(set.Members, redisKey.ToString());
        if (!await write.ExecuteAsync().WaitAsync(ct).ConfigureAwait(false))
            throw new InvalidOperationException("Redis rejected the managed entity transaction.");
    }

    private StoredRecord<TEntity> Deserialize(RedisValue value)
    {
        var raw = (string)value!;
        return mapping is null
            ? StoredDocumentWriter.Read<TEntity>(raw, _scopeFields, RedisDocumentSerialization.Options)
            : new StoredRecord<TEntity>(mapping.Read(raw), null);
    }

    private string Encode(StoredRecord<TEntity> record)
        => mapping is null
            ? StoredDocumentWriter.WriteJson(record, RedisDocumentSerialization.Options)
            : mapping.Create(record.Entity).ToJsonString();

    private string KeyText(RecordKey<TKey> key)
        => mapping?.IsCompositeIdentity == true ? mapping.Identity(key.Identity) : key.Text;

    private RedisSet ResolveSet(ContainerName container)
    {
        if (mapping is null) return RedisSet.Create(route.Source, route.Database, container.Value);
        if (container.Value.Contains('#', StringComparison.Ordinal))
            throw new MappingCompilationException(route.Source, typeof(TEntity),
                "An explicit Redis map pins one Container and cannot accept an ambient partition.");
        return RedisSet.Create(route.Source, route.Database, mapping.MappedContainer);
    }

    private static bool TryBuildKeyOnlyStubs(
        RedisValue[] members,
        RedisSet set,
        out List<StoredRecord<TEntity>> stubs)
    {
        stubs = new List<StoredRecord<TEntity>>(members.Length);
        var prefix = set.RecordPrefix;
        for (var i = 0; i < members.Length; i++)
        {
            var raw = (string?)members[i];
            if (raw is null || !raw.StartsWith(prefix, StringComparison.Ordinal)) return false;
            var keyText = RedisSet.DecodeKey(raw[prefix.Length..]);
            if (!TryParseKey(keyText, out var parsed)) return false;
            var entity = (TEntity)RuntimeHelpers.GetUninitializedObject(typeof(TEntity));
            Descriptor.Identity.Set(entity, parsed);
            stubs.Add(new StoredRecord<TEntity>(entity, null));
        }
        return true;
    }

    private static bool TryParseKey(string raw, out TKey parsed)
    {
        if (typeof(TKey) == typeof(string))
        {
            parsed = (TKey)(object)raw;
            return true;
        }
        if (typeof(TKey) == typeof(Guid) && Guid.TryParse(raw, out var guid))
        {
            parsed = (TKey)(object)guid;
            return true;
        }
        if (typeof(TKey) == typeof(int) && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i32))
        {
            parsed = (TKey)(object)i32;
            return true;
        }
        if (typeof(TKey) == typeof(long) && long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i64))
        {
            parsed = (TKey)(object)i64;
            return true;
        }

        parsed = default!;
        return false;
    }

    private void DemandWrite(string operation) => route.Plan.Demand(DataOperationEffect.Write, operation);

    private void DemandManagedSet(string operation)
    {
        if (route.StorageLifecycle != StorageLifecycle.Managed)
            throw new NotSupportedException(
                $"Redis source '{route.Source}' is External, so Koan does not own a membership registry. " +
                $"Use known-key operations or a registered read-only Function instead of attempting to {operation}.");
    }

    private static InvalidOperationException BoundExceeded(long actual, int maximum) => new(
        $"Redis managed set contains {actual} members, exceeding MaxQueryEntries={maximum}. " +
        "Use known-key access, increase the explicit bound, or choose a query-oriented provider.");

    private TimeSpan? ResolveExpiry(DateTimeOffset? expiresAt)
    {
        if (expiresAt is not { } instant) return null;
        var ttl = instant - _time.GetUtcNow();
        return ttl <= TimeSpan.Zero ? TimeSpan.Zero : ttl;
    }

    private static Expiration RedisExpiry(TimeSpan? expiry) =>
        expiry is { } value ? new Expiration(value) : Expiration.Default;

    private sealed class RedisSet(string prefix)
    {
        internal string RecordPrefix { get; } = prefix + ":record:";
        internal RedisKey Members { get; } = prefix + ":members";

        internal RedisKey Record(string identity) => RecordPrefix + EncodeKey(identity);

        internal static RedisSet Create(string source, int database, string container)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(source + "\n" + database + "\n" + container));
            var tag = Convert.ToHexString(bytes.AsSpan(0, 12)).ToLowerInvariant();
            return new RedisSet("koan:{" + tag + "}");
        }

        private static string EncodeKey(string value)
        {
            if (value.Length is > 0 and <= 256 && value.All(static character =>
                    char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or '~'))
                return value;
            return "b64-" + Convert.ToBase64String(Encoding.UTF8.GetBytes(value))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        internal static string DecodeKey(string encoded)
        {
            if (!encoded.StartsWith("b64-", StringComparison.Ordinal)) return encoded;
            var base64 = encoded[4..].Replace('-', '+').Replace('_', '/');
            var padding = base64.Length % 4;
            if (padding == 2) base64 += "==";
            else if (padding == 3) base64 += "=";
            return Encoding.UTF8.GetString(Convert.FromBase64String(base64));
        }
    }
}
