using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Abstractions.Stores;
using Koan.Cache.Records;
using Microsoft.Extensions.Logging;

namespace Koan.Cache.Topology;

/// <summary>
/// L1/L2 read/write orchestrator, and the one owner of what a stored record means (cache layer 3): it builds every
/// record and its deadline on the host clock, judges freshness on every read, slides, touches, normalises tags and
/// keeps the tag index for a store that has none. A store keeps bytes and one instant.
/// </summary>
/// <remarks>
/// <para>Read path: L1 hit → return; L1 miss → L2 hit → backfill L1 → return; both miss → Miss.</para>
/// <para>Write path: L1 and L2 in parallel. Coherence broadcast is the caller's (<c>CacheClient</c>).</para>
/// <para><see cref="EvictLocal"/> is the receiver-side entry point for peer invalidation: L1 only.</para>
/// </remarks>
internal sealed class LayeredCache
{
    private readonly CacheTopology _topology;
    private readonly CacheNames _names;
    private readonly TimeProvider _time;
    private readonly ILogger<LayeredCache> _logger;
    private readonly Tier? _local;
    private readonly Tier? _remote;

    public LayeredCache(CacheTopology topology, CacheNames names, TimeProvider time, ILogger<LayeredCache> logger)
    {
        _topology = topology ?? throw new ArgumentNullException(nameof(topology));
        _names = names ?? throw new ArgumentNullException(nameof(names));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger;
        _local = topology.LocalRoute is { } local ? Tier.Over(local, topology.TagIndexCapacity) : null;
        _remote = topology.RemoteRoute is { } remote ? Tier.Over(remote, topology.TagIndexCapacity) : null;
        if (_remote is { Local: not null } shared)
        {
            logger.LogWarning(
                "Koan.Cache: remote store '{Store}' keeps no tag index, so tag invalidation reaches only the keys this node wrote.",
                shared.Store.Name);
        }
    }

    public CacheTopology Topology => _topology;

    /// <summary>The names this layer issues to its stores.</summary>
    public CacheNames Names => _names;

    public async ValueTask<CacheFetchResult> Read(CacheKey key, CacheReadOptions options, CacheTier tier, CancellationToken ct)
    {
        _topology.Require(tier, "read");
        var name = _names.Key(key);

        if (tier != CacheTier.RemoteOnly && _local is { } local)
        {
            var hit = await Fetch(local, name, options.AllowStaleFor, ct).ConfigureAwait(false);
            if (hit is not null) return hit.Result;
        }

        if (tier != CacheTier.LocalOnly && _remote is { } remote)
        {
            var hit = await Fetch(remote, name, options.AllowStaleFor, ct).ConfigureAwait(false);
            if (hit is not null)
            {
                if (tier == CacheTier.Layered && _local is { } backfill && hit.Fresh)
                {
                    try
                    {
                        await Backfill(backfill, name, hit, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Koan.Cache: L1 backfill failed for {Key}; serving L2 value.", key.Value);
                    }
                }

                return hit.Result;
            }
        }

        return CacheFetchResult.Miss(new CacheEntryOptions());
    }

    public async ValueTask Write(CacheKey key, CacheValue value, CacheWriteOptions options, CacheTier tier, CancellationToken ct)
    {
        _topology.Require(tier, "write");
        var tags = options.Tags.Count == 0 ? [] : options.Tags.ToArray();
        var name = _names.Key(key);
        var now = _time.GetUtcNow();
        var writes = new List<ValueTask>(2);
        Exception? failure = null;

        try
        {
            if (tier != CacheTier.RemoteOnly && _local is { } local)
                writes.Add(Put(local, name, value, ApplyL1Ttl(options), tags, now, ct));

            if (tier != CacheTier.LocalOnly && _remote is { } remote)
                writes.Add(Put(remote, name, value, options, tags, now, ct));
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        foreach (var write in writes)
        {
            try
            {
                await write.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failure ??= ex;
            }
        }

        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    public async ValueTask<bool> Evict(CacheKey key, CancellationToken ct)
    {
        var name = _names.Key(key);
        var anyRemoved = false;
        if (_local is { } l1) anyRemoved |= await Drop(l1, name, ct).ConfigureAwait(false);
        if (_remote is { } l2) anyRemoved |= await Drop(l2, name, ct).ConfigureAwait(false);
        return anyRemoved;
    }

    /// <summary>Sets the absolute expiry of an entry, or removes it when null, keeping its sliding and stale windows.</summary>
    public async ValueTask Touch(CacheKey key, TimeSpan? newAbsoluteTtl, CacheTier tier, CancellationToken ct)
    {
        _topology.Require(tier, "touch");
        var name = _names.Key(key);
        if (tier != CacheTier.RemoteOnly && _local is { } l1) await Retouch(l1, name, newAbsoluteTtl, ct).ConfigureAwait(false);
        if (tier != CacheTier.LocalOnly && _remote is { } l2) await Retouch(l2, name, newAbsoluteTtl, ct).ConfigureAwait(false);
    }

    /// <summary>Whether a tier holds the key within its stale window: storage presence, not a read.</summary>
    public async ValueTask<bool> Exists(CacheKey key, CacheTier tier, CancellationToken ct)
    {
        _topology.Require(tier, "exists");
        var name = _names.Key(key);
        if (tier != CacheTier.RemoteOnly && _local is { } l1 && await Holds(l1, name, ct).ConfigureAwait(false)) return true;
        if (tier != CacheTier.LocalOnly && _remote is { } l2 && await Holds(l2, name, ct).ConfigureAwait(false)) return true;
        return false;
    }

    /// <summary>
    /// The keys whose record still carries <paramref name="tag"/>, from the shared tier when there is one, each with
    /// whether it is still fresh. A listed key whose record is gone, or was overwritten without the tag, is dropped from
    /// the index on the way.
    /// </summary>
    public async IAsyncEnumerable<(CacheKey Key, bool Fresh)> Tagged(string tag, [EnumeratorCancellation] CancellationToken ct)
    {
        if ((_remote ?? _local) is not { } tier) yield break;
        var now = _time.GetUtcNow();
        var tagName = _names.Tag(tag);
        await foreach (var name in tier.Tags.Keys(tagName, ct).ConfigureAwait(false))
        {
            var content = _names.KeyOf(name) is null ? null : await Open(tier, name, ct).ConfigureAwait(false);
            if (content is { Freshness: not CacheFreshness.Gone } live && live.Content.Tags.Contains(tag, StringComparer.Ordinal))
            {
                yield return (_names.KeyOf(name)!.Value, live.Freshness == CacheFreshness.Fresh);
                continue;
            }

            if (content is { Freshness: CacheFreshness.Gone }) await Drop(tier, name, ct).ConfigureAwait(false);
            await tier.Tags.Unindex(name, [tagName], ct).ConfigureAwait(false);
        }

        async ValueTask<(CacheRecordContent Content, CacheFreshness Freshness)?> Open(Tier from, CacheKeyName key, CancellationToken token)
        {
            var record = await from.Store.Read(key, token).ConfigureAwait(false);
            if (record is not { } found) return null;
            if (!CacheRecordCodec.TryDecode(found.Bytes, out var decoded)) return null;
            return (decoded, decoded.Plan.Judge(found.RemoveAt, now, null));
        }
    }

    /// <summary>Applies a peer invalidation to L1 only: never L2, never republished.</summary>
    public ValueTask<bool> EvictLocal(CacheKey key, CancellationToken ct)
        => _local is { } l1 ? Drop(l1, _names.Key(key), ct) : ValueTask.FromResult(false);

    private async ValueTask<Hit?> Fetch(Tier tier, CacheKeyName key, TimeSpan? readerStale, CancellationToken ct)
    {
        var record = await tier.Store.Read(key, ct).ConfigureAwait(false);
        if (record is not { } found) return null;

        if (!CacheRecordCodec.TryDecode(found.Bytes, out var content))
        {
            _logger.LogWarning(
                "Koan.Cache: the record for {Key} in store '{Store}' could not be read; it is removed and served as a miss.",
                key.Value, tier.Store.Name);
            await Drop(tier, key, ct).ConfigureAwait(false);
            return null;
        }

        var now = _time.GetUtcNow();
        var plan = content.Plan;
        var removeAt = found.RemoveAt;
        switch (plan.Judge(removeAt, now, readerStale))
        {
            case CacheFreshness.Gone:
                await Drop(tier, key, ct).ConfigureAwait(false);
                return null;
            case CacheFreshness.Expired:
                return null;
            case CacheFreshness.Stale:
                return new Hit(Result(content, removeAt), content, removeAt, Fresh: false);
        }

        if (plan.Slide(now) is { } slid)
        {
            removeAt = slid;
            var deadline = CacheExpiryPlan.Deadline(slid, now);
            await tier.Store.Expire(key, deadline, ct).ConfigureAwait(false);
            if (content.Tags.Count > 0) await tier.Tags.Index(key, _names.Tags(content.Tags), deadline, ct).ConfigureAwait(false);
        }

        return new Hit(Result(content, removeAt), content, removeAt, Fresh: true);
    }

    private async ValueTask Put(
        Tier tier, CacheKeyName key, CacheValue value, CacheWriteOptions options, IReadOnlyCollection<string> tags,
        DateTimeOffset now, CancellationToken ct)
    {
        var (plan, freshUntil) = CacheExpiryPlan.For(options, now);
        var deadline = CacheExpiryPlan.Deadline(plan.RemoveAt(freshUntil), now);
        if (deadline is { After.Ticks: <= 0 })
        {
            await Drop(tier, key, ct).ConfigureAwait(false);
            return;
        }

        await tier.Store.Write(key, CacheRecordCodec.Encode(plan, tags, value), deadline, ct).ConfigureAwait(false);
        tier.Local?.Forget(key);
        if (tags.Count > 0) await tier.Tags.Index(key, _names.Tags(tags), deadline, ct).ConfigureAwait(false);
    }

    private async ValueTask Retouch(Tier tier, CacheKeyName key, TimeSpan? ttl, CancellationToken ct)
    {
        var record = await tier.Store.Read(key, ct).ConfigureAwait(false);
        if (record is not { } found || !CacheRecordCodec.TryDecode(found.Bytes, out var content)) return;

        var now = _time.GetUtcNow();
        var (plan, freshUntil) = content.Plan.Touch(ttl, now);
        var deadline = CacheExpiryPlan.Deadline(plan.RemoveAt(freshUntil), now);
        if (deadline is { After.Ticks: <= 0 })
        {
            await Drop(tier, key, ct).ConfigureAwait(false);
            return;
        }

        await tier.Store.Write(key, CacheRecordCodec.Encode(plan, content.Tags, content.Value), deadline, ct).ConfigureAwait(false);
        if (content.Tags.Count > 0) await tier.Tags.Index(key, _names.Tags(content.Tags), deadline, ct).ConfigureAwait(false);
    }

    private async ValueTask<bool> Holds(Tier tier, CacheKeyName key, CancellationToken ct)
        => await tier.Store.Read(key, ct).ConfigureAwait(false) is { } found
           && (found.RemoveAt is not { } at || at > _time.GetUtcNow());

    private static async ValueTask<bool> Drop(Tier tier, CacheKeyName key, CancellationToken ct)
    {
        var removed = await tier.Store.Remove(key, ct).ConfigureAwait(false);
        tier.Local?.Forget(key);
        return removed;
    }

    private async ValueTask Backfill(Tier target, CacheKeyName key, Hit hit, CancellationToken ct)
    {
        // The remaining L2 freshness, clamped for L1; a populate from a read never broadcasts.
        var now = _time.GetUtcNow();
        TimeSpan? remaining = null;
        if (hit.Content.Plan.FreshUntil(hit.RemoveAt) is { } freshUntil)
        {
            remaining = freshUntil - now;
            if (remaining <= TimeSpan.Zero) return;
        }

        var plan = hit.Content.Plan;
        var localTtl = plan.LocalTtl;
        if (remaining is { } left && localTtl is { } l1 && l1 > left) localTtl = left;

        var options = new CacheWriteOptions(
            AbsoluteTtl: remaining,
            L1AbsoluteTtl: localTtl,
            SlidingTtl: plan.Sliding,
            AllowStaleFor: plan.StaleFor,
            Tags: new HashSet<string>(hit.Content.Tags, StringComparer.Ordinal),
            Region: null,
            ScopeId: null,
            ForceCoherenceBroadcast: false);
        await Put(target, key, hit.Content.Value, ApplyL1Ttl(options), hit.Content.Tags, now, ct).ConfigureAwait(false);
    }

    private static CacheFetchResult Result(CacheRecordContent content, DateTimeOffset? removeAt)
    {
        var plan = content.Plan;
        var options = new CacheEntryOptions
        {
            Tags = new HashSet<string>(content.Tags, StringComparer.Ordinal),
            SlidingTtl = plan.Sliding,
            AllowStaleFor = plan.StaleFor,
            L1AbsoluteTtl = plan.LocalTtl,
            ContentKind = content.Value.ContentKind
        };
        return CacheFetchResult.HitResult(content.Value, options, plan.FreshUntil(removeAt), removeAt);
    }

    private static CacheWriteOptions ApplyL1Ttl(CacheWriteOptions options)
    {
        // L1 sees one TTL: the L1-effective one, resolved here.
        var effective = options.GetEffectiveL1Ttl();
        if (effective is null || effective == options.AbsoluteTtl) return options;
        return options with { AbsoluteTtl = effective };
    }

    private sealed record Hit(CacheFetchResult Result, CacheRecordContent Content, DateTimeOffset? RemoveAt, bool Fresh);

    /// <summary>A topology tier: its store, and the tag index the layer uses for it (the store's own, or one in
    /// this process).</summary>
    private sealed record Tier(ICacheStore Store, ITagIndex Tags, LocalTagIndex? Local)
    {
        public static Tier Over(CacheStoreRoute route, int capacity)
        {
            if (route.Binding.Get<ITagIndex>() is { } own) return new Tier(route.Store, own, null);
            var local = new LocalTagIndex(capacity);
            return new Tier(route.Store, local, local);
        }
    }
}
