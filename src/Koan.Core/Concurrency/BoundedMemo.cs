using System.Diagnostics.CodeAnalysis;

namespace Koan.Core.Concurrency;

/// <summary>
/// A bounded, single-flight memo: one value per key, created once however many callers ask for it at the same time.
/// <list type="bullet">
/// <item>At capacity the least recently used entry is evicted to admit a new key, preferring one whose creation has
/// finished so that a creation in progress keeps its single flight; the memo never refuses a key.</item>
/// <item>A failed creation is not kept, so the next caller creates again, unless the memo keeps failures for a
/// declared time; until then every caller receives the same failure.</item>
/// <item>An entry can expire a declared time after it was created; the next caller creates it again.</item>
/// <item>A value that owns a resource is taken with <see cref="Rent"/>. The memo disposes it once it is no longer held:
/// at eviction, expiry or disposal of the memo when no lease is out, otherwise when its last lease returns. A value
/// taken with <c>Get</c> is never disposed by the memo, and one key is used through one of the two.</item>
/// </list>
/// A creation that asks the memo for its own key fails with a correction instead of waiting for itself.
/// </summary>
/// <remarks>
/// Not <see cref="Lazy{T}"/>: under trimming Lazy's generic parameter demands a public parameterless constructor of
/// every value, which memoized values never have and a factory never uses. Each entry is a
/// <see cref="TaskCompletionSource{TResult}"/> instead.
/// </remarks>
public sealed class BoundedMemo<TKey, TValue> : IAsyncDisposable where TKey : notnull
{
    // The entries the current flow is creating, innermost first. A creation that re-enters the memo for its own key
    // would otherwise wait for itself.
    private static readonly AsyncLocal<Creation?> Creating = new();

    private readonly object _gate = new();
    private readonly Dictionary<TKey, Entry> _entries;
    private readonly LinkedList<Entry> _recency = new();
    private readonly int _capacity;
    private readonly TimeSpan _expireAfter;
    private readonly TimeSpan _keepFailuresFor;
    private readonly TimeProvider _time;
    private bool _disposed;

    /// <param name="capacity">The most entries held at once.</param>
    /// <param name="expireAfter">How long a created value is served; <see langword="null"/> serves it until evicted.</param>
    /// <param name="keepFailuresFor">How long a failed creation is served as that failure; <see langword="null"/> keeps
    /// no failure. A cancelled creation is never kept.</param>
    /// <param name="comparer">Key equality; the default comparer when <see langword="null"/>.</param>
    /// <param name="time">The clock for expiry; the system clock when <see langword="null"/>.</param>
    public BoundedMemo(
        int capacity,
        TimeSpan? expireAfter = null,
        TimeSpan? keepFailuresFor = null,
        IEqualityComparer<TKey>? comparer = null,
        TimeProvider? time = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        if (expireAfter is { } expiry) ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(expiry, TimeSpan.Zero, nameof(expireAfter));
        if (keepFailuresFor is { } keep) ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(keep, TimeSpan.Zero, nameof(keepFailuresFor));
        _capacity = capacity;
        _expireAfter = expireAfter ?? Timeout.InfiniteTimeSpan;
        _keepFailuresFor = keepFailuresFor ?? TimeSpan.Zero;
        _entries = new Dictionary<TKey, Entry>(comparer);
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Returns the value for <paramref name="key"/>, creating it with <paramref name="create"/> on this thread when it
    /// is absent. A creation in progress elsewhere is waited for.
    /// </summary>
    public TValue Get(TKey key, Func<TKey, TValue> create)
    {
        ArgumentNullException.ThrowIfNull(create);
        while (true)
        {
            List<Entry>? released = null;
            Entry entry;
            bool admitted;
            lock (_gate) entry = Find(key, owned: false, out admitted, ref released);
            try
            {
                if (admitted)
                {
                    var outer = Creating.Value;
                    Creating.Value = new Creation(entry, outer);
                    try { Settle(entry, create(key), error: null); }
                    catch (Exception error) { Settle(entry, default, error); }
                    finally { Creating.Value = outer; }
                }
                else if (!entry.Result.Task.IsCompleted && CreatingInThisFlow(entry))
                {
                    throw Reentered(key);
                }

                try
                {
                    return entry.Result.Task.GetAwaiter().GetResult();
                }
                catch (OperationCanceledException) when (!admitted && entry.Result.Task.IsCanceled)
                {
                    // The caller that was creating it was cancelled; this one was not, so it starts over.
                }
            }
            finally
            {
                if (released is not null) DisposeEach(released).AsTask().GetAwaiter().GetResult();
            }
        }
    }

    /// <summary>
    /// Returns the value for <paramref name="key"/>, creating it with <paramref name="create"/> when it is absent. The
    /// creation receives the token of the caller that starts it; another caller's token ends only its own wait, and a
    /// creation cancelled by its own caller is started again by the next one still waiting.
    /// </summary>
    public async ValueTask<TValue> Get(
        TKey key,
        Func<TKey, CancellationToken, ValueTask<TValue>> create,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(create);
        var entry = await Acquire(key, create, owned: false, ct).ConfigureAwait(false);
        return entry.Result.Task.Result;
    }

    /// <summary>
    /// Leases the value for <paramref name="key"/>, creating it with <paramref name="create"/> when it is absent, as
    /// <see cref="Get(TKey, Func{TKey, CancellationToken, ValueTask{TValue}}, CancellationToken)"/> does. While a lease
    /// is out the value is not disposed, even after its entry is evicted, expires or the memo is disposed; the memo
    /// disposes it when its last lease returns.
    /// </summary>
    public async ValueTask<Lease> Rent(
        TKey key,
        Func<TKey, CancellationToken, ValueTask<TValue>> create,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(create);
        return new Lease(this, await Acquire(key, create, owned: true, ct).ConfigureAwait(false));
    }

    /// <summary>
    /// Reads the value for <paramref name="key"/> without creating one. A creation in progress elsewhere is waited
    /// for; one in progress in this flow (a creation that asks for its own key) reads as absent, as does a failure.
    /// </summary>
    public bool TryGet(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        Entry? entry;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_entries.TryGetValue(key, out entry) || Expired(entry, _time.GetTimestamp()))
            {
                value = default;
                return false;
            }

            if (entry.Owned) throw MixedUse(owned: false);
            Touch(entry);
        }

        var result = entry.Result.Task;
        if (!result.IsCompleted && !CreatingInThisFlow(entry))
        {
            try { result.Wait(); }
            catch (AggregateException) { }
        }

        if (result.IsCompletedSuccessfully)
        {
            value = result.Result;
            return true;
        }

        value = default;
        return false;
    }

    // The values created so far, for a reader that looks at them all (a parent reading its children): one snapshot
    // taken under the gate, no recency touched. Creations in progress, failures and expired entries are left out.
    internal TValue[] Settled()
    {
        lock (_gate)
        {
            if (_disposed) return [];
            var now = _time.GetTimestamp();
            var settled = new List<TValue>(_entries.Count);
            foreach (var entry in _entries.Values)
            {
                if (entry.Result.Task.IsCompletedSuccessfully && !Expired(entry, now)) settled.Add(entry.Result.Task.Result);
            }

            return [.. settled];
        }
    }

    /// <summary>
    /// Removes the entry for <paramref name="key"/>, so its next use creates it again. A rented value no lease holds is
    /// disposed; one still leased is disposed when its last lease returns. A creation in progress still completes for
    /// the callers waiting on it.
    /// </summary>
    /// <returns>Whether an entry was removed.</returns>
    public bool Forget(TKey key)
    {
        List<Entry>? released = null;
        bool removed;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            removed = _entries.TryGetValue(key, out var entry);
            if (removed) Drop(entry!, ref released);
        }

        if (released is not null) DisposeEach(released).AsTask().GetAwaiter().GetResult();
        return removed;
    }

    /// <summary>
    /// Empties the memo and disposes each rented value no lease holds; a value still leased is disposed when its last
    /// lease returns. A creation in progress still completes for its callers. The memo accepts no further call.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        List<Entry>? released = null;
        lock (_gate)
        {
            if (_disposed) return default;
            _disposed = true;
            while (_recency.Last is { } last) Drop(last.Value, ref released);
        }

        return released is null ? default : DisposeEach(released);
    }

    /// <summary>A rented value. Returning it lets the memo dispose the value once its entry has left the memo.</summary>
    public sealed class Lease : IAsyncDisposable
    {
        private readonly BoundedMemo<TKey, TValue> _memo;
        private readonly Entry _entry;
        private int _returned;

        internal Lease(BoundedMemo<TKey, TValue> memo, Entry entry)
        {
            _memo = memo;
            _entry = entry;
        }

        /// <summary>The rented value.</summary>
        public TValue Value => _entry.Result.Task.Result;

        /// <summary>Returns the lease. Returning it again does nothing.</summary>
        public ValueTask DisposeAsync()
            => Interlocked.Exchange(ref _returned, 1) == 0 ? _memo.Release(_entry) : default;
    }

    private async ValueTask<Entry> Acquire(
        TKey key,
        Func<TKey, CancellationToken, ValueTask<TValue>> create,
        bool owned,
        CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            List<Entry>? released = null;
            Entry entry;
            bool admitted;
            lock (_gate) entry = Find(key, owned, out admitted, ref released);
            var acquired = false;
            try
            {
                if (admitted)
                    await Run(entry, create, ct).ConfigureAwait(false);
                else if (!entry.Result.Task.IsCompleted && CreatingInThisFlow(entry))
                    throw Reentered(key);

                try
                {
                    await entry.Result.Task.WaitAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!admitted && entry.Result.Task.IsCanceled && !ct.IsCancellationRequested)
                {
                    // The caller that was creating it was cancelled; this one was not, so it starts over.
                    continue;
                }

                acquired = true;
                return entry;
            }
            finally
            {
                Exception? releaseError = null;
                if (owned && !acquired)
                {
                    try { await Release(entry).ConfigureAwait(false); }
                    catch (Exception ex) { releaseError = ex; }
                }

                if (released is not null)
                {
                    try { await DisposeEach(released).ConfigureAwait(false); }
                    catch when (!acquired) { throw; }
                    catch
                    {
                        if (owned) await Release(entry).ConfigureAwait(false);
                        throw;
                    }
                }

                if (releaseError is not null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(releaseError);
            }
        }
    }

    private async ValueTask Run(Entry entry, Func<TKey, CancellationToken, ValueTask<TValue>> create, CancellationToken ct)
    {
        Creating.Value = new Creation(entry, Creating.Value);
        try { Settle(entry, await create(entry.Key, ct).ConfigureAwait(false), error: null); }
        catch (Exception error) { Settle(entry, default, error); }
    }

    // Under the gate: the live entry for the key, or a newly admitted one the caller must create. An owned entry is
    // leased to the caller here, so eviction can never dispose it between finding and holding it.
    private Entry Find(TKey key, bool owned, out bool admitted, ref List<Entry>? released)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_entries.TryGetValue(key, out var entry))
        {
            if (!Expired(entry, _time.GetTimestamp()))
            {
                if (entry.Owned != owned) throw MixedUse(owned);
                Touch(entry);
                if (owned) entry.Leases++;
                admitted = false;
                return entry;
            }

            Drop(entry, ref released);
        }

        while (_entries.Count >= _capacity) Drop(Victim(), ref released);
        entry = new Entry(key, owned);
        if (owned) entry.Leases = 1;
        _entries.Add(key, entry);
        _recency.AddFirst(entry.Node);
        admitted = true;
        return entry;
    }

    private void Settle(Entry entry, TValue? value, Exception? error)
    {
        lock (_gate)
        {
            entry.Since = _time.GetTimestamp();
            if (error is null)
                entry.Lifetime = _expireAfter;
            else if (error is not OperationCanceledException && _keepFailuresFor > TimeSpan.Zero)
                entry.Lifetime = _keepFailuresFor;
            else if (entry.Node.List is not null)
            {
                List<Entry>? none = null;
                Drop(entry, ref none);
            }
        }

        if (error is null)
        {
            entry.Result.TrySetResult(value!);
        }
        else if (error is OperationCanceledException cancelled)
        {
            entry.Result.TrySetCanceled(cancelled.CancellationToken);
        }
        else
        {
            entry.Result.TrySetException(error);
            // Every caller rethrows the failure; mark it observed so an unawaited copy is not reported again.
            _ = entry.Result.Task.Exception;
        }
    }

    private ValueTask Release(Entry entry)
    {
        lock (_gate)
        {
            if (--entry.Leases > 0 || entry.Node.List is not null || !entry.Result.Task.IsCompletedSuccessfully)
                return default;
        }

        return DisposeValue(entry.Result.Task.Result);
    }

    // Under the gate. An entry is in the map exactly while its node is in the recency list.
    private void Drop(Entry entry, ref List<Entry>? released)
    {
        _entries.Remove(entry.Key);
        _recency.Remove(entry.Node);
        if (entry.Owned && entry.Leases == 0 && entry.Result.Task.IsCompletedSuccessfully)
            (released ??= []).Add(entry);
    }

    // Under the gate: the least recently used entry whose creation has finished. Evicting one still being created
    // would admit a second creator for its key, so that is done only when every entry is still being created.
    private Entry Victim()
    {
        for (var node = _recency.Last; node is not null; node = node.Previous)
            if (node.Value.Result.Task.IsCompleted) return node.Value;
        return _recency.Last!.Value;
    }

    private void Touch(Entry entry)
    {
        _recency.Remove(entry.Node);
        _recency.AddFirst(entry.Node);
    }

    private bool Expired(Entry entry, long now)
        => entry.Lifetime != Timeout.InfiniteTimeSpan && _time.GetElapsedTime(entry.Since, now) >= entry.Lifetime;

    private static bool CreatingInThisFlow(Entry entry)
    {
        for (var creation = Creating.Value; creation is not null; creation = creation.Outer)
            if (ReferenceEquals(creation.Entry, entry)) return true;
        return false;
    }

    private static async ValueTask DisposeEach(List<Entry> released)
    {
        List<Exception>? errors = null;
        foreach (var entry in released)
        {
            try { await DisposeValue(entry.Result.Task.Result).ConfigureAwait(false); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }

        if (errors is not null) throw new AggregateException("A value the memo released failed to dispose.", errors);
    }

    private static ValueTask DisposeValue(TValue value)
    {
        switch (value)
        {
            case IAsyncDisposable asynchronous:
                return asynchronous.DisposeAsync();
            case IDisposable synchronous:
                synchronous.Dispose();
                break;
        }

        return default;
    }

    private static InvalidOperationException Reentered(TKey key)
        => new($"Creating the memoized value for '{key}' asked the memo for that same key, which would wait for itself. " +
               "Build the value without asking for its own key.");

    private static InvalidOperationException MixedUse(bool owned)
        => new(owned
            ? "This key holds a value taken with Get, which the memo never disposes; it cannot also be rented. Use one of Get or Rent per key."
            : "This key holds a rented value, which the memo disposes; it cannot be read without a lease. Use Rent for it.");

    internal sealed class Entry
    {
        public Entry(TKey key, bool owned)
        {
            Key = key;
            Owned = owned;
            Node = new LinkedListNode<Entry>(this);
        }

        public TKey Key { get; }

        public bool Owned { get; }

        public LinkedListNode<Entry> Node { get; }

        public TaskCompletionSource<TValue> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Leases;

        public long Since;

        public TimeSpan Lifetime = Timeout.InfiniteTimeSpan;
    }

    private sealed record Creation(Entry Entry, Creation? Outer);
}
