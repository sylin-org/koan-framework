using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Abstractions.Stores;
using Koan.Cache.Records;
using Koan.Core.Failures;
using Koan.Core.Hosting.Workers;
using Koan.Core.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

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
/// <para>No call fails because a store did (cache layer 12): a failure the store's <see cref="ICacheStore.Failures"/>
/// knows makes a read a miss and drops a write or a remove, which the tier remembers and its node's last step replays
/// before the store serves again (<see cref="StoreTier"/>). A failure the map does not know reaches the caller.</para>
/// </remarks>
internal sealed class LayeredCache
{
    private readonly CacheTopology _topology;
    private readonly CacheNames _names;
    private readonly TimeProvider _time;
    private readonly ILogger<LayeredCache> _logger;
    private readonly StoreTier? _local;
    private readonly StoreTier? _remote;
    private readonly Lock _tiers = new();
    private readonly bool _sweeps;
    private AdapterNode? _cache;
    private bool _stopped;

    /// <param name="workers">The host's worker switch: a store's expiry sweep is a periodic worker, so a host whose
    /// workers are off (<c>Koan:BackgroundServices:Enabled=false</c>) starts none; expired records still read as misses.</param>
    public LayeredCache(CacheTopology topology, CacheNames names, TimeProvider time, ILogger<LayeredCache> logger,
        IOptions<KoanWorkersOptions>? workers = null)
    {
        _sweeps = workers?.Value.Enabled ?? true;
        _topology = topology ?? throw new ArgumentNullException(nameof(topology));
        _names = names ?? throw new ArgumentNullException(nameof(names));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger;
        _local = topology.LocalRoute is { } local ? StoreTier.Over(local, topology.TagIndexCapacity, time, logger) : null;
        _remote = topology.RemoteRoute is { } remote ? StoreTier.Over(remote, topology.TagIndexCapacity, time, logger) : null;
        if (_remote is { Local: not null } shared)
        {
            logger.LogWarning(
                "Koan.Cache: remote store '{Store}' keeps no tag index, so tag invalidation reaches only the keys this node wrote.",
                shared.Store.Name);
        }
    }

    public CacheTopology Topology => _topology;

    /// <summary>Raised when recovery moves the distributed store's generation: the store's name and its generation.</summary>
    public event Action<string, long>? RemoteGenerationMoved;

    /// <summary>
    /// A peer says it moved the distributed store <paramref name="store"/> to <paramref name="generation"/>. The signal is
    /// a hint, never authority: the generation adopted is capped at the one the store holds, so a forged or inflated
    /// broadcast cannot move it past what a recovery wrote.
    /// </summary>
    public async ValueTask ObserveRemote(string store, long generation, CancellationToken ct)
    {
        if (_remote is not { } remote || !string.Equals(remote.Store.Name, store, StringComparison.OrdinalIgnoreCase)) return;
        if (generation <= remote.Generation) return;
        if (!await remote.Serves(ct).ConfigureAwait(false)) return;
        long stored;
        try
        {
            stored = await StoredGeneration(remote, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (remote.Absorbs(error))
        {
            return;
        }

        remote.Observe(Math.Min(generation, stored));
    }

    /// <summary>The names this layer issues to its stores.</summary>
    public CacheNames Names => _names;

    /// <summary>
    /// Runs under the <c>cache</c> node: adds a node under it for each elected store that declares one, and starts
    /// each store node's run. A store node that cannot serve leaves the <c>cache</c> node degraded, naming it.
    /// </summary>
    public ValueTask Attach(AdapterNode cache, CancellationToken ct)
    {
        Volatile.Write(ref _cache, cache);
        lock (_tiers)
        {
            foreach (var tier in Tiers())
            {
                // Started, not awaited: a store node's run waits for the cache node's, which this step is part of.
                if (tier.Attach(cache, attached => new Recovery(this, attached), sweep: _sweeps && !_stopped) is { } node)
                    _ = Start(node);
            }
        }

        return ValueTask.CompletedTask;

        static async Task Start(AdapterNode node)
        {
            try
            {
                await node.Ready().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The store node's state carries it; the cache node shows it.
            }
        }
    }

    /// <summary>Stops each store's expiry sweep with the host; a store attached after this starts none.</summary>
    public Task Stop(CancellationToken ct)
    {
        lock (_tiers) _stopped = true;
        return Task.WhenAll(Tiers().Select(tier => tier.Stop(ct)));
    }

    public async ValueTask<CacheFetchResult> Read(CacheKey key, CacheReadOptions options, CacheTier tier, CancellationToken ct)
    {
        _topology.Require(tier, "read");
        await Serving(ct).ConfigureAwait(false);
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
        await Serving(ct).ConfigureAwait(false);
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
        await Serving(ct).ConfigureAwait(false);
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
        await Serving(ct).ConfigureAwait(false);
        var name = _names.Key(key);
        if (tier != CacheTier.RemoteOnly && _local is { } l1) await Retouch(l1, name, newAbsoluteTtl, ct).ConfigureAwait(false);
        if (tier != CacheTier.LocalOnly && _remote is { } l2) await Retouch(l2, name, newAbsoluteTtl, ct).ConfigureAwait(false);
    }

    /// <summary>Whether a tier holds the key within its stale window: storage presence, not a read.</summary>
    public async ValueTask<bool> Exists(CacheKey key, CacheTier tier, CancellationToken ct)
    {
        _topology.Require(tier, "exists");
        await Serving(ct).ConfigureAwait(false);
        var name = _names.Key(key);
        if (tier != CacheTier.RemoteOnly && _local is { } l1 && await Holds(l1, name, ct).ConfigureAwait(false)) return true;
        if (tier != CacheTier.LocalOnly && _remote is { } l2 && await Holds(l2, name, ct).ConfigureAwait(false)) return true;
        return false;
    }

    /// <summary>
    /// The keys whose record still carries <paramref name="tag"/>, from the shared tier when there is one, each with
    /// whether it is still fresh. A listed key whose record is gone, or was overwritten without the tag, is dropped from
    /// the index on the way. When the store cannot be walked, nothing is listed, and a <paramref name="flush"/> is
    /// remembered and replayed when the store returns.
    /// </summary>
    public async IAsyncEnumerable<(CacheKey Key, bool Fresh)> Tagged(
        string tag, bool flush, [EnumeratorCancellation] CancellationToken ct)
    {
        await Serving(ct).ConfigureAwait(false);
        if ((_remote ?? _local) is not { } tier) yield break;
        var now = _time.GetUtcNow();
        var tagName = _names.Tag(tag);
        var listed = await Listed(tier, tagName, ct).ConfigureAwait(false);
        if (listed is null)
        {
            if (flush) tier.Lose(new CacheLoss(null, tag));
            yield break;
        }

        foreach (var name in listed)
        {
            var (reached, content) = _names.KeyOf(name) is null ? (true, null) : await Open(tier, name, ct).ConfigureAwait(false);
            if (!reached)
            {
                if (flush) tier.Lose(new CacheLoss(null, tag));
                yield break;
            }

            if (content is { Freshness: not CacheFreshness.Gone } live && live.Content.Tags.Contains(tag, StringComparer.Ordinal))
            {
                yield return (_names.KeyOf(name)!.Value, live.Freshness == CacheFreshness.Fresh);
                continue;
            }

            if (content is { Freshness: CacheFreshness.Gone }) await Drop(tier, name, ct).ConfigureAwait(false);
            await Unindex(tier, name, tagName, ct).ConfigureAwait(false);
        }

        async ValueTask<(bool Reached, (CacheRecordContent Content, CacheFreshness Freshness)? Content)> Open(
            StoreTier from, CacheKeyName key, CancellationToken token)
        {
            CacheRecord? record;
            try
            {
                record = await from.Store.Read(key, token).ConfigureAwait(false);
            }
            catch (Exception error) when (from.Absorbs(error))
            {
                return (false, null);
            }

            if (record is not { } found) return (true, null);
            if (!CacheRecordCodec.TryDecode(found.Bytes, out var decoded)) return (true, null);
            from.Observe(decoded.Generation);
            var freshness = decoded.Generation < from.Generation
                ? CacheFreshness.Gone
                : decoded.Plan.Judge(found.RemoveAt, now, null);
            return (true, (decoded, freshness));
        }
    }

    /// <summary>Applies a peer invalidation to L1 only: never L2, never republished.</summary>
    public async ValueTask<bool> EvictLocal(CacheKey key, CancellationToken ct)
        => _local is { } l1 && await Drop(l1, _names.Key(key), ct).ConfigureAwait(false);

    /// <summary>
    /// The last step of a store node's run: replays the invalidations the store missed, or, after an overflow, moves
    /// the store's generation forward; then reads the generation the store holds. Until it is fine the store is not
    /// read.
    /// </summary>
    internal async ValueTask<StepVerdict> Recover(StoreTier tier, CancellationToken ct)
    {
        var (losses, overflowed) = tier.Losses();
        try
        {
            var generation = await StoredGeneration(tier, ct).ConfigureAwait(false);
            generation = Math.Max(generation, tier.Generation);
            if (overflowed)
            {
                // A stored value at the ceiling cannot move further; it still reads every earlier record as gone.
                if (generation < long.MaxValue) generation++;
                var bytes = new byte[8];
                BinaryPrimitives.WriteInt64LittleEndian(bytes, generation);
                await tier.Store.Write(_names.Generation, bytes, null, ct).ConfigureAwait(false);
            }
            else
            {
                foreach (var loss in losses) await Replay(tier, loss, ct).ConfigureAwait(false);
            }

            tier.Recovered(generation, losses.Count, overflowed);
            if (overflowed && ReferenceEquals(tier, _remote)) RemoteGenerationMoved?.Invoke(tier.Store.Name, generation);
            return StepVerdict.Fine;
        }
        catch (Exception error) when (error is not OperationCanceledException
                                      && tier.Store.Failures.Classify(error, out _) is { Kind: not AdapterFailureKind.Unknown } meaning)
        {
            return StepVerdict.CouldNot(
                AdapterReason.From(meaning.Kind),
                $"Cache store '{tier.Store.Name}' could not be reached to replay the invalidations it missed ({meaning.Kind}).",
                "Restore the store. The cache serves without it meanwhile and replays what it missed when it returns.");
        }
    }

    // The cache node's own state, when it is not serving: first use waits for its run, or throws its correction (a
    // misconfigured pin). One read when it serves.
    private ValueTask Serving(CancellationToken ct)
        => Volatile.Read(ref _cache) is { Status.Serves: false } cache ? cache.Ready(ct) : ValueTask.CompletedTask;

    private IEnumerable<StoreTier> Tiers()
    {
        if (_local is { } local) yield return local;
        if (_remote is { } remote) yield return remote;
    }

    private async ValueTask<Hit?> Fetch(StoreTier tier, CacheKeyName key, TimeSpan? readerStale, CancellationToken ct)
    {
        if (!await tier.Serves(ct).ConfigureAwait(false)) return null;
        CacheRecord? record;
        try
        {
            record = await tier.Store.Read(key, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (tier.Absorbs(error))
        {
            return null;
        }

        if (record is not { } found) return null;

        if (!CacheRecordCodec.TryDecode(found.Bytes, out var content))
        {
            _logger.LogWarning(
                "Koan.Cache: the record for {Key} in store '{Store}' could not be read; it is removed and served as a miss.",
                key.Value, tier.Store.Name);
            await Drop(tier, key, ct).ConfigureAwait(false);
            return null;
        }

        tier.Observe(content.Generation);
        if (content.Generation < tier.Generation)
        {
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
            try
            {
                await tier.Store.Expire(key, deadline, ct).ConfigureAwait(false);
                if (content.Tags.Count > 0) await tier.Tags.Index(key, _names.Tags(content.Tags), deadline, ct).ConfigureAwait(false);
            }
            catch (Exception error) when (tier.Absorbs(error))
            {
                // A slide the store missed only ends the entry at its earlier instant.
            }
        }

        return new Hit(Result(content, removeAt), content, removeAt, Fresh: true);
    }

    private async ValueTask Put(
        StoreTier tier, CacheKeyName key, CacheValue value, CacheWriteOptions options, IReadOnlyCollection<string> tags,
        DateTimeOffset now, CancellationToken ct)
    {
        var (plan, freshUntil) = CacheExpiryPlan.For(options, now);
        var deadline = CacheExpiryPlan.Deadline(plan.RemoveAt(freshUntil), now);
        if (deadline is { After.Ticks: <= 0 })
        {
            await Drop(tier, key, ct).ConfigureAwait(false);
            return;
        }

        // A write the store misses leaves the record it replaces: that record is an invalidation to replay.
        if (!await tier.Serves(ct).ConfigureAwait(false))
        {
            tier.Lose(new CacheLoss(key, null));
            return;
        }

        try
        {
            await tier.Store.Write(key, CacheRecordCodec.Encode(tier.Generation, plan, tags, value), deadline, ct).ConfigureAwait(false);
            tier.Local?.Forget(key);
            if (tags.Count > 0) await tier.Tags.Index(key, _names.Tags(tags), deadline, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (tier.Absorbs(error))
        {
            tier.Lose(new CacheLoss(key, null));
        }
    }

    private async ValueTask Retouch(StoreTier tier, CacheKeyName key, TimeSpan? ttl, CancellationToken ct)
    {
        if (!await tier.Serves(ct).ConfigureAwait(false))
        {
            tier.Lose(new CacheLoss(key, null));
            return;
        }

        try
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

            await tier.Store.Write(key, CacheRecordCodec.Encode(tier.Generation, plan, content.Tags, content.Value), deadline, ct)
                .ConfigureAwait(false);
            if (content.Tags.Count > 0) await tier.Tags.Index(key, _names.Tags(content.Tags), deadline, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (tier.Absorbs(error))
        {
            tier.Lose(new CacheLoss(key, null));
        }
    }

    private async ValueTask<bool> Holds(StoreTier tier, CacheKeyName key, CancellationToken ct)
    {
        if (!await tier.Serves(ct).ConfigureAwait(false)) return false;
        CacheRecord? record;
        try
        {
            record = await tier.Store.Read(key, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (tier.Absorbs(error))
        {
            return false;
        }

        return record is { } found
               && (found.RemoveAt is not { } at || at > _time.GetUtcNow())
               && (!CacheRecordCodec.TryDecode(found.Bytes, out var content) || content.Generation >= tier.Generation);
    }

    private async ValueTask<bool> Drop(StoreTier tier, CacheKeyName key, CancellationToken ct)
    {
        if (!await tier.Serves(ct).ConfigureAwait(false))
        {
            tier.Lose(new CacheLoss(key, null));
            return false;
        }

        try
        {
            var removed = await tier.Store.Remove(key, ct).ConfigureAwait(false);
            tier.Local?.Forget(key);
            return removed;
        }
        catch (Exception error) when (tier.Absorbs(error))
        {
            tier.Lose(new CacheLoss(key, null));
            return false;
        }
    }

    private static async ValueTask Unindex(StoreTier tier, CacheKeyName name, CacheKeyName tag, CancellationToken ct)
    {
        try
        {
            await tier.Tags.Unindex(name, [tag], ct).ConfigureAwait(false);
        }
        catch (Exception error) when (tier.Absorbs(error))
        {
            // The next walk drops it again.
        }
    }

    // The names a tag lists, read whole; null when the store could not be walked.
    private static async ValueTask<List<CacheKeyName>?> Listed(StoreTier tier, CacheKeyName tag, CancellationToken ct)
    {
        if (!await tier.Serves(ct).ConfigureAwait(false)) return null;
        var names = new List<CacheKeyName>();
        try
        {
            await foreach (var name in tier.Tags.Keys(tag, ct).ConfigureAwait(false)) names.Add(name);
        }
        catch (Exception error) when (tier.Absorbs(error))
        {
            return null;
        }

        return names;
    }

    private async ValueTask Replay(StoreTier tier, CacheLoss loss, CancellationToken ct)
    {
        if (loss.Key is { } key)
        {
            await tier.Store.Remove(key, ct).ConfigureAwait(false);
            tier.Local?.Forget(key);
            return;
        }

        var tag = _names.Tag(loss.Tag!);
        var names = new List<CacheKeyName>();
        await foreach (var name in tier.Tags.Keys(tag, ct).ConfigureAwait(false)) names.Add(name);
        foreach (var name in names)
        {
            await tier.Store.Remove(name, ct).ConfigureAwait(false);
            tier.Local?.Forget(name);
            await tier.Tags.Unindex(name, [tag], ct).ConfigureAwait(false);
        }
    }

    private async ValueTask<long> StoredGeneration(StoreTier tier, CancellationToken ct)
    {
        var record = await tier.Store.Read(_names.Generation, ct).ConfigureAwait(false);
        return record is { Bytes.Length: 8 } found ? Math.Max(0, BinaryPrimitives.ReadInt64LittleEndian(found.Bytes.Span)) : 0;
    }

    private async ValueTask Backfill(StoreTier target, CacheKeyName key, Hit hit, CancellationToken ct)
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

    // The last step of a store node: the invalidations it missed are replayed before it serves again.
    private sealed class Recovery(LayeredCache layer, StoreTier tier) : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Verify;

        public int Order => int.MaxValue;

        public string Id => "cache.recover";

        public ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct) => layer.Recover(tier, ct);
    }
}
