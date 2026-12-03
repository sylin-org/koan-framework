using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

using Koan.Cache.Abstractions.Stores;
using Koan.Cache.Adapter.Redis.Infrastructure;
using Koan.Cache.Adapter.Redis.Options;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Redis;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Koan.Cache.Adapter.Redis.Stores;

/// <summary>
/// Distributed L2 <see cref="ICacheStore"/> over Redis. Each record is one string: the removal instant (eight bytes,
/// UTC ticks, zero for never) followed by the record bytes, with a Redis expiry at the same instant. Tags are Redis
/// sets of record names (<see cref="ITagIndex"/>), kept at least as long as their longest record.
/// </summary>
/// <remarks>
/// The store's node (under the pillar's <c>cache</c> node) stands on the shared <c>redis</c> node, whose probe reaches
/// the server: when Redis is down, the cache node is degraded and the layer does not call the store.
/// </remarks>
[ProviderPriority(Constants.ProviderPriority)]
public sealed class RedisCacheStore : ICacheStore, ITagIndex
{
    private const int InstantBytes = sizeof(long);

    // Moves the instant of an existing record: the stored instant and the Redis expiry change together.
    private const string ExpireScript = """
        if redis.call('EXISTS', KEYS[1]) == 0 then return 0 end
        redis.call('SETRANGE', KEYS[1], 0, ARGV[1])
        local ttlMs = tonumber(ARGV[2])
        if ttlMs < 0 then redis.call('PERSIST', KEYS[1]) else redis.call('PEXPIRE', KEYS[1], ttlMs) end
        return 1
        """;

    // Adds a member to a tag set and keeps the set for at least as long as the member's record.
    private const string IndexTagScript = """
        local currentMs = redis.call('PTTL', KEYS[1])
        redis.call('SADD', KEYS[1], ARGV[1])
        local ttlMs = tonumber(ARGV[2])
        if ttlMs < 0 then
            redis.call('PERSIST', KEYS[1])
        elseif currentMs == -2 or (currentMs >= 0 and ttlMs > currentMs) then
            redis.call('PEXPIRE', KEYS[1], ttlMs)
        end
        return 1
        """;

    // What the client's failures and the server's error replies mean (core layer 5.8).
    private static readonly FailureMap Map = new FailureMap()
        .For<RedisConnectionException>(AdapterFailureKind.Unreachable)
        .For<RedisTimeoutException>(AdapterFailureKind.Timeout)
        .For<RedisServerException>(
            static error => [error.Message.Split(' ', 2)[0]],
            ("NOAUTH", AdapterFailureKind.Unauthenticated),
            ("WRONGPASS", AdapterFailureKind.Unauthenticated),
            ("NOPERM", AdapterFailureKind.Forbidden),
            ("READONLY", AdapterFailureKind.Forbidden),
            ("LOADING", AdapterFailureKind.Transient),
            ("BUSY", AdapterFailureKind.Overloaded),
            ("OOM", AdapterFailureKind.Overloaded),
            ("MASTERDOWN", AdapterFailureKind.Unreachable));

    private readonly IDatabase _database;

    public RedisCacheStore(IConnectionMultiplexer multiplexer, IOptions<RedisCacheAdapterOptions> options)
    {
        ArgumentNullException.ThrowIfNull(multiplexer);
        var value = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _database = multiplexer.GetDatabase(value.Database >= 0 ? value.Database : -1);
    }

    public string Name => Constants.ProviderId;

    public CacheStorePlacement Placement => CacheStorePlacement.Remote;

    /// <inheritdoc />
    public FailureMap Failures => Map;

    /// <inheritdoc />
    public NodeDeclaration Declare(string id) => new(id, "cache")
    {
        Owner = this,
        Dependencies = [NodeDependency.On(RedisAdapter.NodeId)],
        Profile = new AdapterProfile { Timeout = TimeSpan.FromSeconds(5) }
    };

    public async ValueTask<CacheRecord?> Read(CacheKeyName key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var raw = await _database.StringGetAsync(RecordKey(key)).ConfigureAwait(false);
        if (!raw.HasValue) return null;

        ReadOnlyMemory<byte> stored = (byte[])raw!;
        if (stored.Length < InstantBytes) return new CacheRecord(ReadOnlyMemory<byte>.Empty, null);
        var ticks = BinaryPrimitives.ReadInt64LittleEndian(stored.Span);
        var removeAt = ticks == 0 ? (DateTimeOffset?)null : new DateTimeOffset(ticks, TimeSpan.Zero);
        return new CacheRecord(stored[InstantBytes..], removeAt);
    }

    public async ValueTask Write(CacheKeyName key, ReadOnlyMemory<byte> record, CacheDeadline? removeAt, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var stored = new byte[InstantBytes + record.Length];
        WriteInstant(stored, removeAt);
        record.Span.CopyTo(stored.AsSpan(InstantBytes));
        var expiry = removeAt is { } deadline ? new Expiration(deadline.After) : Expiration.Default;
        await _database.StringSetAsync(RecordKey(key), stored, expiry).ConfigureAwait(false);
    }

    public async ValueTask Expire(CacheKeyName key, CacheDeadline? removeAt, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var instant = new byte[InstantBytes];
        WriteInstant(instant, removeAt);
        await _database.ScriptEvaluateAsync(ExpireScript, [RecordKey(key)], [instant, Milliseconds(removeAt)]).ConfigureAwait(false);
    }

    public async ValueTask<bool> Remove(CacheKeyName key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return await _database.KeyDeleteAsync(RecordKey(key)).ConfigureAwait(false);
    }

    public async ValueTask Index(CacheKeyName key, IReadOnlyCollection<CacheKeyName> tags, CacheDeadline? removeAt, CancellationToken ct)
    {
        var ttlMs = Milliseconds(removeAt);
        foreach (var tag in tags)
        {
            ct.ThrowIfCancellationRequested();
            await _database.ScriptEvaluateAsync(IndexTagScript, [TagKey(tag)], [key.Value, ttlMs]).ConfigureAwait(false);
        }
    }

    public async IAsyncEnumerable<CacheKeyName> Keys(CacheKeyName tag, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var member in _database.SetScanAsync(TagKey(tag)).WithCancellation(ct).ConfigureAwait(false))
        {
            var value = member.ToString();
            if (!string.IsNullOrEmpty(value)) yield return new CacheKeyName(value);
        }
    }

    public async ValueTask Unindex(CacheKeyName key, IReadOnlyCollection<CacheKeyName> tags, CancellationToken ct)
    {
        foreach (var tag in tags)
        {
            ct.ThrowIfCancellationRequested();
            await _database.SetRemoveAsync(TagKey(tag), key.Value).ConfigureAwait(false);
        }
    }

    private static void WriteInstant(Span<byte> target, CacheDeadline? removeAt)
        => BinaryPrimitives.WriteInt64LittleEndian(target, removeAt is { } deadline ? deadline.At.UtcTicks : 0L);

    private static long Milliseconds(CacheDeadline? removeAt)
        => removeAt is { } deadline ? Math.Max(1L, (long)Math.Ceiling(deadline.After.TotalMilliseconds)) : -1L;

    private static RedisKey RecordKey(CacheKeyName key) => (RedisKey)key.Value;

    private static RedisKey TagKey(CacheKeyName tag) => (RedisKey)tag.Value;
}
