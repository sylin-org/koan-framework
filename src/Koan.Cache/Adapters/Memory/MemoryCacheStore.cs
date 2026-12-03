using Koan.Cache.Abstractions.Stores;
using Koan.Core;
using Microsoft.Extensions.Caching.Memory;

namespace Koan.Cache.Adapters.Memory;

/// <summary>
/// Process-local <see cref="ICacheStore"/> over <see cref="IMemoryCache"/>: it keeps each record with its instant and
/// lets <see cref="IMemoryCache"/> drop it after the deadline's duration. Default L1 candidate; lower
/// <c>[ProviderPriority]</c> than persistent stores like SQLite. The layer keeps its tag index.
/// </summary>
[ProviderPriority(10)]
internal sealed class MemoryCacheStore(IMemoryCache cache) : ICacheStore
{
    public string Name => "memory";

    public CacheStorePlacement Placement => CacheStorePlacement.Local;

    public ValueTask<CacheRecord?> Read(CacheKeyName key, CancellationToken ct)
        => ValueTask.FromResult(cache.TryGetValue(key.Value, out Kept? kept) && kept is not null
            ? new CacheRecord(kept.Bytes, kept.RemoveAt)
            : (CacheRecord?)null);

    public ValueTask Write(CacheKeyName key, ReadOnlyMemory<byte> record, CacheDeadline? removeAt, CancellationToken ct)
    {
        Keep(key, new Kept(record.ToArray(), removeAt?.At), removeAt);
        return ValueTask.CompletedTask;
    }

    public ValueTask Expire(CacheKeyName key, CacheDeadline? removeAt, CancellationToken ct)
    {
        if (cache.TryGetValue(key.Value, out Kept? kept) && kept is not null)
            Keep(key, kept with { RemoveAt = removeAt?.At }, removeAt);
        return ValueTask.CompletedTask;
    }

    public ValueTask<bool> Remove(CacheKeyName key, CancellationToken ct)
    {
        var existed = cache.TryGetValue(key.Value, out _);
        cache.Remove(key.Value);
        return ValueTask.FromResult(existed);
    }

    private void Keep(CacheKeyName key, Kept kept, CacheDeadline? removeAt)
    {
        var options = new MemoryCacheEntryOptions();
        if (removeAt is { } deadline) options.AbsoluteExpirationRelativeToNow = deadline.After;
        cache.Set(key.Value, kept, options);
    }

    private sealed record Kept(byte[] Bytes, DateTimeOffset? RemoveAt);
}
