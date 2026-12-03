using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Abstractions.Stores;
using Koan.Cache.Records;

namespace Koan.Tests.Cache.Topology.Support;

/// <summary>The names the layer issues in these specs: the host particle <c>test</c>.</summary>
internal static class TestNames
{
    public static readonly CacheNames Names = new("test");
}

/// <summary>
/// Test double: an in-memory <see cref="ICacheStore"/> with a chosen placement that keeps the bytes and instant it is
/// given, never reads a clock and counts every call. It keeps no tag index; <see cref="IndexedCacheStore"/> does.
/// </summary>
internal class FakeCacheStore(string name, CacheStorePlacement placement) : ICacheStore
{
    private readonly ConcurrentDictionary<string, CacheRecord> _records = new(StringComparer.Ordinal);

    public string Name { get; } = name;
    public CacheStorePlacement Placement { get; } = placement;

    public int ReadCount;
    public int WriteCount;
    public int ExpireCount;
    public int RemoveCount;
    public CacheDeadline? LastDeadline { get; private set; }

    public ValueTask<CacheRecord?> Read(CacheKeyName key, CancellationToken ct)
    {
        Interlocked.Increment(ref ReadCount);
        return ValueTask.FromResult(_records.TryGetValue(key.Value, out var record) ? record : (CacheRecord?)null);
    }

    public ValueTask Write(CacheKeyName key, ReadOnlyMemory<byte> record, CacheDeadline? removeAt, CancellationToken ct)
    {
        Interlocked.Increment(ref WriteCount);
        LastDeadline = removeAt;
        _records[key.Value] = new CacheRecord(record.ToArray(), removeAt?.At);
        return ValueTask.CompletedTask;
    }

    public ValueTask Expire(CacheKeyName key, CacheDeadline? removeAt, CancellationToken ct)
    {
        Interlocked.Increment(ref ExpireCount);
        if (_records.TryGetValue(key.Value, out var record)) _records[key.Value] = record with { RemoveAt = removeAt?.At };
        return ValueTask.CompletedTask;
    }

    public ValueTask<bool> Remove(CacheKeyName key, CancellationToken ct)
    {
        Interlocked.Increment(ref RemoveCount);
        return ValueTask.FromResult(_records.TryRemove(key.Value, out _));
    }

    public bool Holds(CacheKeyName name) => _records.ContainsKey(name.Value);

    public bool Contains(string key) => _records.ContainsKey(TestNames.Names.Key(new CacheKey(key)).Value);

    /// <summary>Stores raw bytes as if another writer had, without counting a write.</summary>
    public void SeedRaw(CacheKey key, byte[] bytes, DateTimeOffset? removeAt) => _records[TestNames.Names.Key(key).Value] = new CacheRecord(bytes, removeAt);

    /// <summary>Stores a record the way the layer would at <paramref name="now"/>, without counting a write.</summary>
    public void Seed(CacheKey key, CacheValue value, CacheWriteOptions options, DateTimeOffset now)
    {
        var (plan, freshUntil) = CacheExpiryPlan.For(options, now);
        var tags = options.Tags.ToArray();
        _records[TestNames.Names.Key(key).Value] = new CacheRecord(CacheRecordCodec.Encode(0, plan, tags, value), plan.RemoveAt(freshUntil));
    }

    /// <summary>The record under <paramref name="key"/>, decoded; null when there is none.</summary>
    public (CacheRecordContent Content, DateTimeOffset? RemoveAt)? Opened(string key)
        => _records.TryGetValue(TestNames.Names.Key(new CacheKey(key)).Value, out var record) && CacheRecordCodec.TryDecode(record.Bytes, out var content)
            ? (content, record.RemoveAt)
            : null;
}

/// <summary>A <see cref="FakeCacheStore"/> with its own tag index.</summary>
internal class IndexedCacheStore(string name, CacheStorePlacement placement) : FakeCacheStore(name, placement), ITagIndex
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _tags = new(StringComparer.Ordinal);

    public ValueTask Index(CacheKeyName key, IReadOnlyCollection<CacheKeyName> tags, CacheDeadline? removeAt, CancellationToken ct)
    {
        foreach (var tag in tags)
            _tags.GetOrAdd(tag.Value, _ => new ConcurrentDictionary<string, byte>(StringComparer.Ordinal))[key.Value] = 0;
        return ValueTask.CompletedTask;
    }

    public async IAsyncEnumerable<CacheKeyName> Keys(CacheKeyName tag, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        if (!_tags.TryGetValue(tag.Value, out var keys)) yield break;
        foreach (var key in keys.Keys) yield return new CacheKeyName(key);
    }

    public ValueTask Unindex(CacheKeyName key, IReadOnlyCollection<CacheKeyName> tags, CancellationToken ct)
    {
        foreach (var tag in tags)
            if (_tags.TryGetValue(tag.Value, out var keys)) keys.TryRemove(key.Value, out _);
        return ValueTask.CompletedTask;
    }

    public bool Lists(string tag, string key)
        => _tags.TryGetValue(TestNames.Names.Tag(tag).Value, out var keys) && keys.ContainsKey(TestNames.Names.Key(new CacheKey(key)).Value);
}
