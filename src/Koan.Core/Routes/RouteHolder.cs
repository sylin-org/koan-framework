using System.Collections.Concurrent;
using Koan.Core.Concurrency;

namespace Koan.Core.Routes;

/// <summary>
/// One holder per route (ARCH-0151, core layer 5.4): the driver's per-route object (a data source, a multiplexer, a
/// handler), or, for a driver that pools by connection string itself, the normalized string. The adapter supplies only
/// how to open one; the holder owns how many exist, when each is opened, and when each is disposed.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A route is opened once however many callers ask at the same time, and a failed open is not kept
/// (<see cref="BoundedMemo{TKey,TValue}"/>).</item>
/// <item><see cref="Rent(string, CancellationToken)"/> lends a client for a scope. At capacity the least recently used
/// route is evicted; a client still lent is disposed when its last lease returns.</item>
/// <item><see cref="Hold(string)"/> keeps a client for the holder's life, for a consumer that lives as long as the host.
/// At most <c>capacity</c> routes are held; disposing the holder disposes every client it opened.</item>
/// </list>
/// Routes are compared after trimming, ordinally.
/// </remarks>
/// <typeparam name="TClient">What one route holds.</typeparam>
public sealed class RouteHolder<TClient> : IAsyncDisposable, IDisposable where TClient : notnull
{
    private readonly BoundedMemo<string, TClient> _routes;
    private readonly ConcurrentDictionary<string, BoundedMemo<string, TClient>.Lease> _held = new(StringComparer.Ordinal);
    private readonly Func<string, CancellationToken, ValueTask<TClient>> _open;
    private readonly int _capacity;
    private readonly object _holding = new();
    private int _disposed;

    /// <param name="open">Opens the client for a normalized route. It runs once per route at a time.</param>
    /// <param name="capacity">The most routes open at once.</param>
    /// <param name="time">The clock; the system clock when null.</param>
    public RouteHolder(Func<string, CancellationToken, ValueTask<TClient>> open, int capacity = 64, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _open = open;
        _capacity = capacity;
        _routes = new BoundedMemo<string, TClient>(capacity, comparer: StringComparer.Ordinal, time: time);
    }

    /// <summary>Lends the client for <paramref name="route"/>, opening it when absent. Return the lease when done.</summary>
    public ValueTask<BoundedMemo<string, TClient>.Lease> Rent(string route, CancellationToken ct = default)
        => _routes.Rent(Normalize(route), _open, ct);

    /// <summary>
    /// Lends the client for <paramref name="route"/> to a synchronous caller. It blocks while another caller opens the
    /// same route.
    /// </summary>
    public BoundedMemo<string, TClient>.Lease Rent(string route)
        => Rent(route, CancellationToken.None).AsTask().GetAwaiter().GetResult();

    /// <summary>
    /// The client for <paramref name="route"/>, kept open until the holder is disposed: for a consumer that lives as long
    /// as the host and has no scope to return a lease from.
    /// </summary>
    /// <exception cref="InvalidOperationException">The holder already keeps <c>capacity</c> routes.</exception>
    public TClient Hold(string route)
    {
        var key = Normalize(route);
        if (_held.TryGetValue(key, out var held)) return held.Value;
        lock (_holding)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
            if (_held.TryGetValue(key, out held)) return held.Value;
            if (_held.Count >= _capacity)
                throw new InvalidOperationException(
                    $"This host already keeps {_capacity} distinct routes open for its whole life. " +
                    "Consolidate the configured routes, or start a separate host; the routes one host holds are bounded.");
            held = Rent(key);
            _held[key] = held;
            return held.Value;
        }
    }

    /// <summary>Returns every held client and disposes every client no lease holds; a lent one is disposed on return.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        BoundedMemo<string, TClient>.Lease[] held;
        lock (_holding)
        {
            held = _held.Values.ToArray();
            _held.Clear();
        }

        foreach (var lease in held) await lease.DisposeAsync().ConfigureAwait(false);
        await _routes.DisposeAsync().ConfigureAwait(false);
    }

    /// <inheritdoc cref="DisposeAsync" />
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private static string Normalize(string route)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(route);
        return route.Trim();
    }
}
