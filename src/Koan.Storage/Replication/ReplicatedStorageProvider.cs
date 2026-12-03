using System.Runtime.CompilerServices;
using Koan.Core.Capabilities;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Storage.Abstractions;
using Koan.Storage.Streams;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.Storage.Replication;

/// <summary>
/// One replicated profile: a cache store and a durable store composed into one, as a node over the two tiers' nodes
/// (ARCH-0151, storage layer 7). A write lands in the cache and is journalled; <see cref="ReplicaSync"/> pushes it to the
/// durable tier on core's worker and retry schedule. A read falls through to the durable tier and pulls the object into
/// the cache. A watermark keeps the cache under its quota by dropping what the durable tier already has.
/// </summary>
/// <remarks>
/// The node, <c>storage:replicated:&lt;profile&gt;</c>, needs both tiers' nodes, and loads the manifest and journal (from
/// <see cref="LocalCacheOptions.StatePath"/>, by default <c>.koan/storage-replica/&lt;profile&gt;</c>) before it is ready.
/// It shows Degraded while the durable tier refuses changes. Every call waits for it to serve.
/// </remarks>
public sealed class ReplicatedStorageProvider : IBlobStore, IRangedRead, IListOperations
{
    /// <summary>How often the worker looks for changes to push.</summary>
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    /// <summary>When a change the durable tier refused is tried again: 5 s doubling to 5 min, ten retries.</summary>
    internal static readonly RetrySchedule Retry = new()
    {
        FirstDelay = TimeSpan.FromSeconds(5),
        MaxDelay = TimeSpan.FromMinutes(5),
        MaxAttempts = 10
    };

    private readonly IBlobStore _cache;
    private readonly IBlobStore _durable;
    private readonly IRangedRead? _cacheRange;
    private readonly IRangedRead? _durableRange;
    private readonly IListOperations? _durableList;
    private readonly LocalCacheOptions _cacheOptions;
    private readonly AdapterGraph? _graph;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Func<IBlobStore, ContainerName, CancellationToken, ValueTask> _provision;
    private readonly ReplicaManifest _manifest;
    private readonly ReplicaJournal _journal;
    private readonly HashSet<string> _listed = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _loading = new(1, 1);
    private bool _loaded;
    private StorageNames? _names;

    /// <param name="cache">The cache tier.</param>
    /// <param name="durable">The durable tier.</param>
    /// <param name="profile">The profile it serves; it names the node and the default state route.</param>
    /// <param name="cacheOptions">The cache quota and where the state lives.</param>
    /// <param name="graph">The host's graph the node is declared in; every call waits on it.</param>
    /// <param name="logger">Where sync failures and evictions are written.</param>
    /// <param name="provision">Step P1 for a container on the durable tier, before the first push to it.</param>
    public ReplicatedStorageProvider(
        IBlobStore cache,
        IBlobStore durable,
        string profile,
        LocalCacheOptions? cacheOptions,
        AdapterGraph? graph,
        ILogger? logger = null,
        Func<IBlobStore, ContainerName, CancellationToken, ValueTask>? provision = null)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(durable);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);

        _cache = cache;
        _durable = durable;
        _cacheRange = CapabilityBinding.Of(cache).Get<IRangedRead>();
        _durableRange = CapabilityBinding.Of(durable).Get<IRangedRead>();
        _durableList = CapabilityBinding.Of(durable).Get<IListOperations>();
        _cacheOptions = cacheOptions ?? new LocalCacheOptions();
        _graph = graph;
        _time = graph?.Time ?? TimeProvider.System;
        _logger = logger ?? NullLogger.Instance;
        _provision = provision ?? (static (_, _, _) => ValueTask.CompletedTask);
        NodeId = $"storage:replicated:{profile}";

        var state = LocalRoute.Of(_cacheOptions.StatePath, $"storage-replica/{profile}");
        _manifest = new ReplicaManifest(state.Combine("manifest.jsonl"));
        _journal = new ReplicaJournal(state.Combine("journal.jsonl"), Retry);
    }

    public string Name => $"replicated:{_cache.Name}:{_durable.Name}";
    public StorageProviderPlacement Placement => StorageProviderPlacement.Composite;

    /// <summary>The node's id, <c>storage:replicated:&lt;profile&gt;</c>.</summary>
    public string NodeId { get; }

    // A key either tier would refuse is refused before either sees it, and a key either tier folds is folded: the
    // stricter of the two key rules, so the manifest names an object as both tiers do.
    public StorageNames Names => _names ??= new StorageNames
    {
        Keys = _cache.Names.Keys with
        {
            MaxBytes = Math.Min(_cache.Names.Keys.MaxBytes, _durable.Names.Keys.MaxBytes),
            Forbidden = string.Concat(_cache.Names.Keys.Forbidden, _durable.Names.Keys.Forbidden),
            Casing = _cache.Names.Keys.Casing == _durable.Names.Keys.Casing
                ? _cache.Names.Keys.Casing
                : StorageNameCasing.Lower
        }
    };

    /// <summary>A node over the two tiers' nodes, with the state load and the sync verdict as its steps.</summary>
    public NodeDeclaration Node => new(NodeId, "storage")
    {
        Owner = this,
        Dependencies = [NodeDependency.On(_cache.Node.Id), NodeDependency.On(_durable.Node.Id)],
        Steps = [new Loaded(this), new Current(this)]
    };

    public async Task Write(ContainerName container, ObjectKey key, HashedContent content, string? contentType, CancellationToken ct = default)
    {
        await Ready(ct).ConfigureAwait(false);
        var (cache, _) = Tiers(container, key);
        await Tier(_cache, () => _cache.Write(cache.Container, cache.Key, content, contentType, ct)).ConfigureAwait(false);

        // The cache read the content to its end, so its length is known; its entity tag is the cache's.
        var stat = await Tier(_cache, () => _cache.Head(cache.Container, cache.Key, ct)).ConfigureAwait(false);
        var sequence = await _journal.Append(ReplicaOp.Put, container.Logical, key.Value, ct).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        _manifest.Set(new ReplicaEntry(container.Logical, key.Value, content.Length, stat?.ETag, contentType,
            Cached: true, Synced: false, now, now, sequence));
    }

    public async Task<Stream> OpenRead(ContainerName container, ObjectKey key, CancellationToken ct = default)
    {
        await Ready(ct).ConfigureAwait(false);
        var (cache, durable) = Tiers(container, key);
        try
        {
            var stream = await Tier(_cache, () => _cache.OpenRead(cache.Container, cache.Key, ct)).ConfigureAwait(false);
            _manifest.Touch(container.Logical, key.Value, _time.GetUtcNow());
            return stream;
        }
        catch (Exception ex) when (Missing(_cache, ex))
        {
        }

        var stat = await DurableStat(durable.Container, durable.Key, ct).ConfigureAwait(false);
        Stream source;
        try
        {
            source = await _durable.OpenRead(durable.Container, durable.Key, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (Missing(_durable, ex))
        {
            throw NotInEither(container, key, ex);
        }

        // Pull-through: buffered once (memory, then a temporary file), written to the cache with the durable copy's
        // content type, and the buffered copy returned.
        BufferedBlob buffered;
        await using (source)
        {
            buffered = await BlobStreams.Buffer(source, ct).ConfigureAwait(false);
        }

        try
        {
            await using (var content = new HashedContent(buffered.Content))
                await Tier(_cache, () => _cache.Write(cache.Container, cache.Key, content, stat?.ContentType, ct)).ConfigureAwait(false);
            buffered.Content.Position = 0;
        }
        catch
        {
            await buffered.Content.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        var now = _time.GetUtcNow();
        _manifest.Set(new ReplicaEntry(container.Logical, key.Value, buffered.Length, stat?.ETag, stat?.ContentType,
            Cached: true, Synced: true, stat?.LastModified ?? now, now, Sequence: 0));
        return buffered.Content;
    }

    public async Task<(Stream Stream, long? Length)> OpenReadRange(ContainerName container, ObjectKey key, long from, long? to, CancellationToken ct = default)
    {
        await Ready(ct).ConfigureAwait(false);
        var (cache, durable) = Tiers(container, key);
        try
        {
            var range = _cacheRange ?? throw NoRange(_cache);
            var result = await Tier(_cache, () => range.OpenReadRange(cache.Container, cache.Key, from, to, ct)).ConfigureAwait(false);
            _manifest.Touch(container.Logical, key.Value, _time.GetUtcNow());
            return result;
        }
        catch (Exception ex) when (Missing(_cache, ex))
        {
        }

        var durableRange = _durableRange ?? throw NoRange(_durable);
        try
        {
            return await Tier(_durable, () => durableRange.OpenReadRange(durable.Container, durable.Key, from, to, ct)).ConfigureAwait(false);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
        {
            throw NotInEither(container, key, ex);
        }
    }

    /// <summary>Removes the object from the cache at once and from the durable tier through the journal; true when
    /// either tier held it.</summary>
    public async Task<bool> Delete(ContainerName container, ObjectKey key, CancellationToken ct = default)
    {
        await Ready(ct).ConfigureAwait(false);
        var (cache, durable) = Tiers(container, key);
        var cached = false;
        try
        {
            cached = await Tier(_cache, () => _cache.Delete(cache.Container, cache.Key, ct)).ConfigureAwait(false);
        }
        catch (Exception ex) when (Missing(_cache, ex))
        {
        }

        var known = _manifest.Remove(container.Logical, key.Value)
                    || await DurableStat(durable.Container, durable.Key, ct).ConfigureAwait(false) is not null;
        if (!cached && !known) return false;

        await _journal.Append(ReplicaOp.Delete, container.Logical, key.Value, ct).ConfigureAwait(false);
        return true;
    }

    public async Task<ObjectStat?> Head(ContainerName container, ObjectKey key, CancellationToken ct = default)
    {
        await Ready(ct).ConfigureAwait(false);
        var (cache, durable) = Tiers(container, key);
        try
        {
            if (await _cache.Head(cache.Container, cache.Key, ct).ConfigureAwait(false) is { } stat) return stat;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Any cache fault degrades to the durable tier, logged.
            _logger.LogDebug(ex, "Replicated: cache Head failed for {Key}, falling back to durable", key);
        }

        return await DurableStat(durable.Container, durable.Key, ct).ConfigureAwait(false);
    }

    // The durable tier's stat; null for absence, however the tier reports it.
    private async Task<ObjectStat?> DurableStat(ContainerName container, ObjectKey key, CancellationToken ct)
    {
        try
        {
            return await _durable.Head(container, key, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (Missing(_durable, ex))
        {
            return null;
        }
    }

    /// <summary>The objects of <paramref name="container"/> the manifest knows; on the first listing of a container the
    /// durable tier's listing is merged in.</summary>
    public async IAsyncEnumerable<ListedBlob> ListObjects(
        ContainerName container,
        string? prefix = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await Ready(ct).ConfigureAwait(false);
        bool first;
        lock (_listed) first = _listed.Add(container.Logical);
        if (first && _durableList is { } list)
        {
            var now = _time.GetUtcNow();
            await foreach (var item in list.ListObjects(_durable.Names.Container(container.Logical), null, ct).ConfigureAwait(false))
            {
                if (_manifest.Get(container.Logical, item.Key) is null)
                    _manifest.Set(new ReplicaEntry(container.Logical, item.Key, item.Size, item.ETag, null,
                        Cached: false, Synced: true, item.LastModified, now, Sequence: 0));
            }
        }

        foreach (var entry in _manifest.In(container.Logical))
        {
            if (prefix is not null && !entry.Key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            yield return new ListedBlob(entry.Key, entry.Size, entry.Changed, entry.ETag);
        }
    }

    /// <summary>
    /// One pass of the worker: pushes every change that is due, rewrites the journal with what is left, keeps the cache
    /// under its quota, and saves the manifest. A change the durable tier refuses waits on <see cref="Retry"/>. True when
    /// whether the store is behind changed, so the worker rechecks its node.
    /// </summary>
    internal async Task<bool> Sync(CancellationToken ct)
    {
        var before = _journal.Behind;
        var taken = 0;
        foreach (var pending in _journal.Due(_time.GetUtcNow()))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (pending.Op == ReplicaOp.Put) await Push(pending, ct).ConfigureAwait(false);
                else await Remove(pending, ct).ConfigureAwait(false);
                _journal.Taken(pending);
                taken++;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Replicated: the durable store '{Durable}' refused {Op} of '{Key}' in '{Container}'; it is retried",
                    _durable.Name, pending.Op, pending.Key, pending.Container);
                _journal.Failed(pending, _time.GetUtcNow());
            }
        }

        if (taken > 0) await _journal.Compact(ct).ConfigureAwait(false);
        await Evict(ct).ConfigureAwait(false);
        await _manifest.Save(ct).ConfigureAwait(false);
        var after = _journal.Behind;
        return before != after;
    }

    /// <summary>Saves the manifest, for the worker's stop.</summary>
    internal Task Save(CancellationToken ct) => _manifest.Save(ct);

    private async Task Push(ReplicaPending pending, CancellationToken ct)
    {
        var cacheContainer = _cache.Names.Container(pending.Container);
        var cacheKey = _cache.Names.Key(pending.Key);
        // Gone from the cache: a later change of the object replaced this one, or nothing is left to push.
        if (await _cache.Head(cacheContainer, cacheKey, ct).ConfigureAwait(false) is not { } stat) return;

        var durableContainer = _durable.Names.Container(pending.Container);
        await _provision(_durable, durableContainer, ct).ConfigureAwait(false);
        await using (var source = await _cache.OpenRead(cacheContainer, cacheKey, ct).ConfigureAwait(false))
        await using (var content = new HashedContent(source))
            await _durable.Write(durableContainer, _durable.Names.Key(pending.Key), content, stat.ContentType, ct).ConfigureAwait(false);

        if (_manifest.Get(pending.Container, pending.Key) is { } entry && entry.Sequence == pending.Sequence)
            _manifest.Set(entry with { Synced = true, ETag = stat.ETag });
    }

    private async Task Remove(ReplicaPending pending, CancellationToken ct)
    {
        try
        {
            await _durable.Delete(_durable.Names.Container(pending.Container), _durable.Names.Key(pending.Key), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (Missing(_durable, ex))
        {
        }
    }

    private async Task Evict(CancellationToken ct)
    {
        if (string.Equals(_cacheOptions.Policy, "pinned", StringComparison.OrdinalIgnoreCase)) return;
        if (_cacheOptions.ParseMaxSizeBytes() is not { } max || max <= 0) return;

        var size = _manifest.CachedSize();
        var high = (long)(max * _cacheOptions.HighWatermark / 100.0);
        var low = (long)(max * _cacheOptions.LowWatermark / 100.0);
        if (size <= high) return;

        foreach (var entry in _manifest.Evictable())
        {
            if (size <= low) break;
            ct.ThrowIfCancellationRequested();
            try
            {
                await _cache.Delete(_cache.Names.Container(entry.Container), _cache.Names.Key(entry.Key), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (Missing(_cache, ex))
            {
            }

            size -= entry.Size;
            _manifest.Set(entry with { Cached = false });
        }
    }

    private async ValueTask Ready(CancellationToken ct)
    {
        var graph = _graph ?? throw new InvalidOperationException(
            $"The replicated store '{Name}' serves through the host's graph; compose it with AddKoan().");
        await graph.Node(NodeId).Ready(ct).ConfigureAwait(false);
    }

    private async Task Load(CancellationToken ct)
    {
        await _loading.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_loaded) return;
            await _manifest.Load(ct).ConfigureAwait(false);
            await _journal.Load(ct).ConfigureAwait(false);
            _loaded = true;
        }
        finally
        {
            _loading.Release();
        }
    }

    // Each tier names the object through its own grammar, both before either tier is called.
    private ((ContainerName Container, ObjectKey Key) Cache, (ContainerName Container, ObjectKey Key) Durable) Tiers(
        ContainerName container,
        ObjectKey key)
        => ((_cache.Names.Container(container.Logical), _cache.Names.Key(key.Value)),
            (_durable.Names.Container(container.Logical), _durable.Names.Key(key.Value)));

    // A tier's failure, given the meaning the tier's own failure map gives it, so the layer reads it as the tier meant it;
    // a failure the tier's map does not know passes as it is.
    private static async Task<T> Tier<T>(IBlobStore tier, Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or AdapterFailureException)
                                   && tier.Failures.Classify(ex, out var code) is { Kind: not AdapterFailureKind.Unknown } meaning)
        {
            throw new AdapterFailureException(meaning, code, retrySafe: false,
                $"The replicated tier '{tier.Name}' refused the call ({meaning.Kind}).", innerException: ex, nodeId: tier.Node.Id);
        }
    }

    private static Task Tier(IBlobStore tier, Func<Task> call)
        => Tier<bool>(tier, async () =>
        {
            await call().ConfigureAwait(false);
            return true;
        });

    private static AdapterFailureException NotInEither(ContainerName container, ObjectKey key, Exception inner)
        => new(AdapterFailureKind.NotFound, nativeCode: null, retrySafe: false,
            $"'{key}' in container '{container.Logical}' is in neither the cache nor the durable store.", innerException: inner);

    // A tier's absence, classified through its own failure map, never by message text.
    private static bool Missing(IBlobStore tier, Exception failure)
        => failure is AdapterFailureException { Kind: AdapterFailureKind.NotFound }
           || (failure is not OperationCanceledException
               && tier.Failures.Classify(failure, out _).Kind == AdapterFailureKind.NotFound);

    // Every store Koan ships reads ranges natively, so each tier normally has one.
    private static NotSupportedException NoRange(IBlobStore tier)
        => new($"The replicated tier '{tier.Name}' does not read byte ranges; reference a store that does for this tier.");

    /// <summary>Provision: the manifest and journal are loaded before the node is ready, once.</summary>
    private sealed class Loaded(ReplicatedStorageProvider store) : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Provision;
        public int Order => 0;
        public string Id => "storage:replicated:load";

        public async ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
        {
            await store.Load(ct).ConfigureAwait(false);
            return StepVerdict.Fine;
        }
    }

    /// <summary>Verify: Degraded while the durable tier refuses changes, by how many.</summary>
    private sealed class Current(ReplicatedStorageProvider store) : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Verify;
        public int Order => 0;
        public string Id => "storage:replicated:sync";

        public ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
        {
            var (retrying, gaveUp) = store._journal.Behind;
            return ValueTask.FromResult(retrying + gaveUp == 0
                ? StepVerdict.Fine
                : StepVerdict.Degraded(AdapterReason.MissingDependency,
                    $"Behind by {retrying + gaveUp}: the durable store '{store._durable.Name}' refused them " +
                    $"({retrying} retried, {gaveUp} past {Retry.MaxAttempts} retries).",
                    $"Make '{store._durable.Name}' accept writes; a change past its retries is tried again when its object " +
                    "changes or the host restarts."));
        }
    }
}
