using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Koan.Core.Capabilities;
using Koan.Core.Nodes;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Model;
using Koan.Data.Core;
using Koan.Storage.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.Storage.Catalogue;

/// <summary>
/// The Entity catalogue of instances (ARCH-0151, storage section 13; card ST9): a rebuildable view of what each store
/// holds, kept by the layer in step with every write and delete through it. The store stays the truth: a container is
/// answered from the catalogue only once it is current, and until then from the store, while it is rebuilt in the
/// background by listing the store. A catalogue write that fails never fails the blob operation; the container is
/// rebuilt instead.
/// </summary>
/// <remarks>
/// The catalogue is active only while data's default source serves, a state the graph decides: its node,
/// <c>storage:catalogue</c>, holds an optional dependency on it. A write or delete the layer makes while the catalogue
/// is not active is remembered, and every container is rebuilt on its next listing once it is active again. A change
/// made to a store outside the layer is not seen until its container is rebuilt.
/// </remarks>
internal sealed class StorageCatalogue
{
    private const int StaleDeleteBatchSize = 128;
    private const int MutationGateCount = 64;
    /// <summary>The catalogue's node id.</summary>
    public const string NodeId = "storage:catalogue";

    private readonly AdapterGraph _graph;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Channel<Rebuild> _rebuilds = Channel.CreateUnbounded<Rebuild>(new UnboundedChannelOptions { SingleReader = true });
    private readonly SemaphoreSlim[] _mutationGates = Enumerable.Range(0, MutationGateCount).Select(static _ => new SemaphoreSlim(1, 1)).ToArray();

    // Per container (StoredContainer id): what this process knows, and the generation it was proven in.
    private readonly ConcurrentDictionary<string, (StoredContainerState State, long Generation)> _known = new(StringComparer.Ordinal);

    // The active stamp for each rebuilding container.
    private readonly ConcurrentDictionary<string, Rebuilding> _rebuilding = new(StringComparer.Ordinal);

    // Raised when the layer changed a store while the catalogue was not active: every container proven before is
    // rebuilt on its next listing.
    private long _generation;
    private int _missed;

    public StorageCatalogue(AdapterGraph graph, TimeProvider? time = null, ILogger<StorageCatalogue>? logger = null)
    {
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        _time = time ?? graph.Time;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <summary>The catalogue's node: an optional dependency on data's default source, by capability.</summary>
    public static NodeDeclaration Node => new(NodeId, "storage")
    {
        Dependencies = [NodeDependency.OnCapability<IDataDefaultSource>(required: false)]
    };

    /// <summary>Whether data's default source serves now, so the catalogue is kept.</summary>
    public bool Active
    {
        get
        {
            foreach (var node in _graph.Nodes)
            {
                if (node.Capabilities.Has(typeof(IDataDefaultSource)) && node.Status.Serves)
                    return true;
            }

            return false;
        }
    }

    /// <summary>What the store's node reports while the catalogue is kept: forward-only for a store that cannot be
    /// listed; otherwise the containers being rebuilt, whose listings come from the store; null when nothing is.</summary>
    public string? Note(string storeNode, object? store)
    {
        if (!Active) return null;
        if (store is not null && CapabilityBinding.Of(store).Get<IListOperations>() is null)
            return "Catalogue forward-only: the store cannot be listed, so rows come from the writes and deletes through the layer.";

        var containers = _rebuilding.Values.Where(item => item.Store == storeNode).Select(static item => item.Container)
            .Order(StringComparer.Ordinal).ToArray();
        return containers.Length == 0
            ? null
            : $"Catalogue rebuilding for {string.Join(", ", containers)}; listings come from the store.";
    }

    // ---- kept in step by the layer ----

    /// <summary>The store took a write: its row is the object as written, with the entity tag and last change the store
    /// stated for it.</summary>
    public async Task Written(IBlobStore store, string storeNode, ContainerName container, ObjectKey key, long size,
        string? contentType, string? hash, WrittenObject written, CancellationToken ct)
    {
        if (!Active)
        {
            Missed();
            return;
        }

        Kept();
        var id = StoredInstance.IdOf(storeNode, container.Value, key.Value);
        var mutation = await EnterMutation(storeNode, container.Value, ct).ConfigureAwait(false);
        try
        {
            // The store's entity tag and last change, as it stated them; the length, type and hash are the layer's.
            await new StoredInstance
            {
                Id = id,
                Store = storeNode,
                Container = container.Value,
                Key = key.Value,
                Size = size,
                ContentType = contentType,
                ContentHash = hash,
                ETag = written.ETag,
                LastModified = written.LastModified ?? _time.GetUtcNow(),
                RebuildStamp = CurrentStamp(storeNode, container.Value)
            }.Save(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Lost(store, storeNode, container, ex);
        }
        finally
        {
            mutation?.Dispose();
        }
    }

    /// <summary>The store no longer holds the object.</summary>
    public async Task Deleted(IBlobStore store, string storeNode, ContainerName container, ObjectKey key, CancellationToken ct)
    {
        if (!Active)
        {
            Missed();
            return;
        }

        Kept();
        var id = StoredInstance.IdOf(storeNode, container.Value, key.Value);
        var mutation = await EnterMutation(storeNode, container.Value, ct).ConfigureAwait(false);
        try
        {
            await StoredInstance.Remove(id, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Lost(store, storeNode, container, ex);
        }
        finally
        {
            mutation?.Dispose();
        }
    }

    // ---- answering listings ----

    /// <summary>
    /// The container's listing from the catalogue when it is current, with content type and hash; null when the store
    /// must answer (the catalogue is not active, or the container is not current, in which case a rebuild is started).
    /// </summary>
    public async Task<IAsyncEnumerable<StorageObjectInfo>?> Listing(
        IBlobStore store,
        string storeNode,
        ContainerName container,
        string? prefix,
        CancellationToken ct)
    {
        if (!Active) return null;

        var id = StoredContainer.IdOf(storeNode, container.Value);
        var generation = Volatile.Read(ref _generation);
        StoredContainer? row;
        try
        {
            if (!Data<StoredInstance, string>.SupportsUnorderedStream()) return null;
            if (_known.TryGetValue(id, out var known) && known.Generation == generation)
                return known.State == StoredContainerState.Current ? Rows(storeNode, container.Value, prefix, ct) : null;

            row = await StoredContainer.Get(id, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Storage catalogue: the state of '{Container}' on '{Store}' could not be read; the store answers",
                container.Value, storeNode);
            return null;
        }

        if (row is { State: StoredContainerState.Current } && generation == 0)
        {
            _known[id] = (StoredContainerState.Current, generation);
            return Rows(storeNode, container.Value, prefix, ct);
        }

        if (row is { State: StoredContainerState.ForwardOnly } && CapabilityBinding.Of(store).Get<IListOperations>() is null)
        {
            _known[id] = (StoredContainerState.ForwardOnly, generation);
            return null;
        }

        Start(store, storeNode, container);
        return null;
    }

    // The catalogue delegates row streaming and query scope to Data.
    private static async IAsyncEnumerable<StorageObjectInfo> Rows(
        string storeNode,
        string container,
        string? prefix,
        CancellationToken listingCt,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var linked = listingCt.CanBeCanceled && ct.CanBeCanceled && listingCt != ct
            ? CancellationTokenSource.CreateLinkedTokenSource(listingCt, ct)
            : null;
        var effectiveCt = linked?.Token ?? (ct.CanBeCanceled ? ct : listingCt);
        await foreach (var row in Data<StoredInstance, string>.UnorderedStream(ContainerRows(storeNode, container), effectiveCt)
                           .WithCancellation(effectiveCt).ConfigureAwait(false))
        {
            effectiveCt.ThrowIfCancellationRequested();
            if (prefix is not null && !row.Key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            yield return new StorageObjectInfo(row.Key, row.Size, row.LastModified, row.ContentType, row.ETag, row.ContentHash);
        }
    }

    private static QueryDefinition ContainerRows(string storeNode, string container)
        => QueryDefinition.All.Where(Filter.All(Filter.Eq(nameof(StoredInstance.Store), storeNode),
            Filter.Eq(nameof(StoredInstance.Container), container)));

    // ---- rebuilding ----

    /// <summary>Starts a rebuild of <paramref name="container"/> unless one runs.</summary>
    public void Start(IBlobStore store, string storeNode, ContainerName container)
    {
        var id = StoredContainer.IdOf(storeNode, container.Value);
        var rebuilding = new Rebuilding(storeNode, container.Value);
        if (!_rebuilding.TryAdd(id, rebuilding)) return;
        _known[id] = (StoredContainerState.Rebuilding, Volatile.Read(ref _generation));
        _rebuilds.Writer.TryWrite(new Rebuild(store, storeNode, container, rebuilding));
        _ = Recheck(storeNode);
    }

    /// <summary>The rebuilds waiting, in order; the worker reads them.</summary>
    public ChannelReader<Rebuild> Rebuilds => _rebuilds.Reader;

    /// <summary>
    /// Rebuilds one container: every object the store lists becomes a row, with its content type and, where the store
    /// states one, its hash; rows the store no longer lists go, except those the layer wrote or deleted meanwhile, which
    /// keep the layer's answer. A store that cannot be listed is forward-only.
    /// </summary>
    public async Task Run(Rebuild rebuild, CancellationToken ct)
    {
        var (store, storeNode, container, rebuilding) = rebuild;
        var id = StoredContainer.IdOf(storeNode, container.Value);
        var generation = Volatile.Read(ref _generation);
        try
        {
            if (!Active) return;
            var binding = CapabilityBinding.Of(store);
            if (binding.Get<IListOperations>() is not { } list)
            {
                await State(id, storeNode, container.Value, StoredContainerState.ForwardOnly, ct).ConfigureAwait(false);
                _known[id] = (StoredContainerState.ForwardOnly, generation);
                return;
            }

            using (await EnterMutation(storeNode, container.Value, ct).ConfigureAwait(false))
                await State(id, storeNode, container.Value, StoredContainerState.Rebuilding, ct).ConfigureAwait(false);
            var hashes = binding.Get<IContentHashes>();
            await foreach (var item in Listed(list, container, ct).ConfigureAwait(false))
            {
                var key = store.Names.Key(item.Key);
                var rowId = StoredInstance.IdOf(storeNode, container.Value, key.Value);
                using (await EnterMutation(storeNode, container.Value, ct).ConfigureAwait(false))
                {
                    var existing = await StoredInstance.Get(rowId, ct).ConfigureAwait(false);
                    if (existing?.RebuildStamp == rebuilding.Stamp) continue;
                    // Head must be fresh under the mutation gate: Deleted may have removed the object
                    // after the listing and before this row was admitted.
                    var stat = await store.Head(container, key, ct).ConfigureAwait(false);
                    if (stat is null) continue;
                    var hash = hashes is null ? null : await hashes.ContentHash(container, key, ct).ConfigureAwait(false);
                    await new StoredInstance
                    {
                        Id = rowId, Store = storeNode, Container = container.Value, Key = key.Value,
                        Size = stat.Length ?? item.Size, ContentType = stat.ContentType, ContentHash = hash,
                        ETag = stat.ETag ?? item.ETag,
                        LastModified = stat.LastModified ?? item.LastModified,
                        RebuildStamp = rebuilding.Stamp
                    }.Save(ct).ConfigureAwait(false);
                }
            }

            var stale = new List<string>(StaleDeleteBatchSize);
            await foreach (var row in Data<StoredInstance, string>.UnorderedStream(
                               ContainerRows(storeNode, container.Value), ct).WithCancellation(ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                if (row.RebuildStamp != rebuilding.Stamp) stale.Add(row.Id);
                if (stale.Count == StaleDeleteBatchSize)
                {
                    await RemoveStale(storeNode, container.Value, rebuilding, stale, ct).ConfigureAwait(false);
                    stale.Clear();
                }
            }

            if (stale.Count > 0) await RemoveStale(storeNode, container.Value, rebuilding, stale, ct).ConfigureAwait(false);
            using (await EnterMutation(storeNode, container.Value, ct).ConfigureAwait(false))
            {
                // A live mutation may have invalidated the rebuild while its last catalogue write was pending.
                if (ReferenceEquals(_rebuilding.GetValueOrDefault(id), rebuilding) &&
                    Volatile.Read(ref rebuilding.Failed) == 0 &&
                    Volatile.Read(ref _generation) == generation)
                {
                    await State(id, storeNode, container.Value, StoredContainerState.Current, ct).ConfigureAwait(false);
                    _known[id] = (StoredContainerState.Current, generation);
                    _rebuilding.TryRemove(id, out _);
                }
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Storage catalogue: rebuilding '{Container}' on '{Store}' failed; the store answers, and its next listing tries again",
                container.Value, storeNode);
            _known.TryRemove(id, out _);
        }
        finally
        {
            var retry = false;
            using (await EnterMutation(storeNode, container.Value, CancellationToken.None).ConfigureAwait(false))
            {
                if (ReferenceEquals(_rebuilding.GetValueOrDefault(id), rebuilding))
                {
                    if (Volatile.Read(ref rebuilding.Failed) != 0)
                    {
                        _known.TryRemove(id, out _);
                        retry = true;
                    }
                    _rebuilding.TryRemove(id, out _);
                }
            }
            if (retry && Active) Start(store, storeNode, container);
            await Recheck(storeNode).ConfigureAwait(false);
        }
    }

    // The store's listing of the whole container; a container that does not exist holds nothing.
    private static async IAsyncEnumerable<ListedBlob> Listed(IListOperations list, ContainerName container, [EnumeratorCancellation] CancellationToken ct)
    {
        var items = list.ListObjects(container, null, ct).GetAsyncEnumerator(ct);
        try
        {
            while (true)
            {
                try
                {
                    if (!await items.MoveNextAsync().ConfigureAwait(false)) yield break;
                }
                catch (Koan.Core.Failures.AdapterFailureException failure) when (failure.Kind == Koan.Core.Failures.AdapterFailureKind.NotFound)
                {
                    yield break;
                }

                yield return items.Current;
            }
        }
        finally
        {
            await items.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task State(string id, string storeNode, string container, StoredContainerState state, CancellationToken ct)
        => await new StoredContainer
        {
            Id = id,
            Store = storeNode,
            Container = container,
            State = state,
            Completed = state == StoredContainerState.Current ? _time.GetUtcNow() : null
        }.Save(ct).ConfigureAwait(false);

    private async ValueTask<MutationLease> EnterMutation(string storeNode, string container, CancellationToken ct)
    {
        var hash = StringComparer.Ordinal.GetHashCode(StoredContainer.IdOf(storeNode, container)) & int.MaxValue;
        var gate = _mutationGates[hash % _mutationGates.Length];
        await gate.WaitAsync(ct).ConfigureAwait(false);
        return new MutationLease(gate);
    }

    private string? CurrentStamp(string storeNode, string container)
        => _rebuilding.TryGetValue(StoredContainer.IdOf(storeNode, container), out var rebuilding) ? rebuilding.Stamp : null;

    internal async Task RemoveStale(
        string storeNode, string container, Rebuilding rebuilding, List<string> candidates, CancellationToken ct)
    {
        using var mutation = await EnterMutation(storeNode, container, ct).ConfigureAwait(false);
        var rows = await StoredInstance.Get(candidates, ct).ConfigureAwait(false);
        var safe = new List<string>(rows.Count);
        foreach (var row in rows)
        {
            if (row is not null && row.RebuildStamp != rebuilding.Stamp) safe.Add(row.Id);
        }
        if (safe.Count > 0) await StoredInstance.Remove(safe, ct).ConfigureAwait(false);
    }

    // A change the catalogue could not record: the container is rebuilt, never served stale.
    private void Lost(IBlobStore store, string storeNode, ContainerName container, Exception error)
    {
        _logger.LogWarning(error, "Storage catalogue: a change to '{Container}' on '{Store}' was not recorded; the container is rebuilt",
            container.Value, storeNode);
        _known.TryRemove(StoredContainer.IdOf(storeNode, container.Value), out _);
        if (_rebuilding.TryGetValue(StoredContainer.IdOf(storeNode, container.Value), out var rebuilding))
            Interlocked.Exchange(ref rebuilding.Failed, 1);
        if (Active) Start(store, storeNode, container);
    }

    // One outage raises the generation once, however many changes it missed; the next active change ends it.
    private void Missed()
    {
        if (Interlocked.CompareExchange(ref _missed, 1, 0) == 0) Interlocked.Increment(ref _generation);
    }

    private void Kept() => Volatile.Write(ref _missed, 0);

    private async Task Recheck(string storeNode)
    {
        if (!_graph.TryGetNode(storeNode, out var node)) return;
        try
        {
            await node.Recheck().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Storage catalogue: rechecking '{Store}' failed", storeNode);
        }
    }

    /// <summary>A container waiting to be rebuilt.</summary>
    internal sealed record Rebuild(IBlobStore Store, string StoreNode, ContainerName Container, Rebuilding Rebuilding);

    /// <summary>A rebuild in progress: the ids the layer wrote or deleted since it began.</summary>
    internal sealed class Rebuilding(string store, string container)
    {
        public string Store { get; } = store;
        public string Container { get; } = container;
        public string Stamp { get; } = Guid.NewGuid().ToString("N");
        public int Failed;
    }

    private sealed class MutationLease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}

