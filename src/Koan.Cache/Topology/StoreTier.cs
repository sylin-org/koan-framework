using Koan.Cache.Abstractions.Stores;
using Koan.Cache.Records;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Microsoft.Extensions.Logging;

namespace Koan.Cache.Topology;

/// <summary>An invalidation a store never received: a record's name, or a tag to flush.</summary>
internal readonly record struct CacheLoss(CacheKeyName? Key, string? Tag);

/// <summary>
/// One elected store as the layer uses it (cache layer 12): the store, the tag index the layer uses for it (the store's
/// own, or one in this process), the store's node once the <c>cache</c> node has run, the invalidations it missed and
/// the generation its records are written under.
/// </summary>
/// <remarks>
/// A store whose node cannot serve is not called: a read is a miss, a write and a remove are dropped and remembered.
/// The list is bounded; past it the layer remembers only that it overflowed, and recovery bumps the store's generation,
/// so every earlier record reads as gone once. A child node gets no background retry, so a call that finds the store
/// down rechecks it, at most once per the node's timeout on the host clock. A store that keeps records past their
/// instant (<see cref="IExpirySweep"/>) is swept on a worker over its node from the moment the node exists.
/// </remarks>
internal sealed class StoreTier
{
    /// <summary>How many lost invalidations a tier keeps before it bumps the generation instead.</summary>
    internal const int LossCapacity = 1024;

    private readonly object _gate = new();
    private readonly List<CacheLoss> _losses = [];
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private AdapterNode? _node;
    private ExpirySweep? _sweep;
    private bool _overflowed;
    private long _generation;
    private long _doubtedAt;
    private int _doubting;
    private int _warned;

    private StoreTier(ICacheStore store, ITagIndex tags, LocalTagIndex? local, TimeProvider time, ILogger logger)
    {
        Store = store;
        Tags = tags;
        Local = local;
        _time = time;
        _logger = logger;
    }

    public ICacheStore Store { get; }

    public ITagIndex Tags { get; }

    /// <summary>The index this process keeps for a store that keeps none.</summary>
    public LocalTagIndex? Local { get; }

    /// <summary>The store's node under the <c>cache</c> node; null for a store with nothing to reach, or before the
    /// <c>cache</c> node has run.</summary>
    public AdapterNode? Node => Volatile.Read(ref _node);

    /// <summary>The generation this tier writes records under, and below which a record reads as gone.</summary>
    public long Generation => Interlocked.Read(ref _generation);

    public static StoreTier Over(CacheStoreRoute route, int capacity, TimeProvider time, ILogger logger)
    {
        if (route.Binding.Get<ITagIndex>() is { } own) return new StoreTier(route.Store, own, null, time, logger);
        var local = new LocalTagIndex(capacity);
        return new StoreTier(route.Store, local, local, time, logger);
    }

    /// <summary>
    /// Adds the store's node under <paramref name="cache"/>, with <paramref name="recovery"/> as its last step, once,
    /// and starts its expiry sweep when the store has one and <paramref name="sweep"/> allows it; null for a store that
    /// declares no node.
    /// </summary>
    public AdapterNode? Attach(AdapterNode cache, Func<StoreTier, IInitializationStep> recovery, bool sweep)
    {
        if (Node is { } attached) return attached;
        if (Store.Declare($"{cache.Id}/{Store.Name}") is null) return null;
        var node = cache.Child(Store.Name, id =>
        {
            var declared = Store.Declare(id)!;
            return declared with { Steps = [.. declared.Steps, recovery(this)] };
        });
        Volatile.Write(ref _node, node);
        if (sweep && Store is IExpirySweep expiring)
        {
            _sweep = new ExpirySweep(this, expiring, node, _time, _logger);
            _ = _sweep.StartAsync(CancellationToken.None);
        }

        return node;
    }

    /// <summary>Stops the store's expiry sweep, waiting at most its drain for the sweep in hand.</summary>
    public Task Stop(CancellationToken ct) => _sweep?.StopAsync(ct) ?? Task.CompletedTask;

    /// <summary>
    /// Whether <paramref name="error"/> is a failure the store's map knows: then it counts against the store (warn
    /// once, recheck its node) and the call goes on without it. Anything else, and a cancellation, reaches the caller.
    /// </summary>
    public bool Absorbs(Exception error)
    {
        if (error is OperationCanceledException) return false;
        var meaning = Store.Failures.Classify(error, out var nativeCode);
        if (meaning.Kind == AdapterFailureKind.Unknown) return false;
        Failed(meaning, nativeCode);
        return true;
    }

    /// <summary>Whether a call may go to the store now. A store node still waiting for its first run is waited for; one
    /// that cannot serve is rechecked, at most once per its timeout.</summary>
    public async ValueTask<bool> Serves(CancellationToken ct)
    {
        if (Node is not { } node) return true;
        var status = node.Status;
        if (status.Serves) return true;
        if (status.State == NodeState.Pending)
        {
            try
            {
                await node.Ready(ct).ConfigureAwait(false);
                return true;
            }
            catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                status = node.Status;
            }
        }

        Warn(status.Reason?.ToString() ?? status.State.ToString(), status.Message);
        Doubt();
        return false;
    }

    // A store call failed with a failure the store's map knows: warn once, and recheck the store's node.
    private void Failed(FailureMeaning meaning, string? nativeCode)
    {
        Warn(nativeCode is null ? meaning.Kind.ToString() : $"{meaning.Kind}, {nativeCode}", "a call failed");
        Doubt();
    }

    /// <summary>Remembers an invalidation the store never received.</summary>
    public void Lose(CacheLoss loss)
    {
        lock (_gate)
        {
            if (_overflowed) return;
            if (_losses.Count >= LossCapacity)
            {
                _overflowed = true;
                _losses.Clear();
                return;
            }

            _losses.Add(loss);
        }
    }

    /// <summary>The invalidations to replay, and whether the list overflowed.</summary>
    public (IReadOnlyList<CacheLoss> Losses, bool Overflowed) Losses()
    {
        lock (_gate) return ([.. _losses], _overflowed);
    }

    /// <summary>A recovery replayed <paramref name="replayed"/> losses, or bumped the generation after an overflow.</summary>
    public void Recovered(long generation, int replayed, bool overflowed)
    {
        lock (_gate)
        {
            if (overflowed)
            {
                _losses.Clear();
                _overflowed = false;
            }
            else
            {
                _losses.RemoveRange(0, Math.Min(replayed, _losses.Count));
            }
        }

        Observe(generation);
        if (Interlocked.Exchange(ref _warned, 0) == 1)
        {
            _logger.LogInformation(
                overflowed
                    ? "Koan.Cache: store '{Store}' serves again; it missed more invalidations than it keeps, so its generation moved to {Generation} and every earlier record reads as gone."
                    : "Koan.Cache: store '{Store}' serves again; the invalidations it missed were replayed (generation {Generation}).",
                Store.Name, generation);
        }
    }

    /// <summary>Moves the generation forward to one another instance wrote under; never back.</summary>
    public void Observe(long generation)
    {
        long seen;
        while ((seen = Generation) < generation && Interlocked.CompareExchange(ref _generation, generation, seen) != seen)
        {
        }
    }

    private void Warn(string reason, string message)
    {
        if (Interlocked.Exchange(ref _warned, 1) == 1) return;
        _logger.LogWarning(
            "Koan.Cache: store '{Store}' cannot serve ({Reason}: {Message}). Its reads miss and its writes and removes are " +
            "dropped; the removes are replayed when it returns. Until then another instance can serve a replaced value " +
            "until that record expires.",
            Store.Name, reason, message);
    }

    private void Doubt()
    {
        if (Node is not { } node) return;
        var now = _time.GetUtcNow().UtcTicks;
        var last = Interlocked.Read(ref _doubtedAt);
        if (last != 0 && now - last < node.Declaration.Profile.Timeout.Ticks) return;
        if (Interlocked.Exchange(ref _doubting, 1) == 1) return;
        Interlocked.Exchange(ref _doubtedAt, now);
        _ = Recheck(node);
    }

    private async Task Recheck(AdapterNode node)
    {
        try
        {
            await node.Recheck().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _logger.LogDebug(error, "Koan.Cache: rechecking store '{Store}' failed.", Store.Name);
        }
        finally
        {
            Volatile.Write(ref _doubting, 0);
        }
    }
}
