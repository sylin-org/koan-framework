using Koan.Core.Failures;
using Koan.Core.Routes;
using Microsoft.Extensions.Hosting;

namespace Koan.Core.Nodes;

/// <summary>
/// A background loop an adapter or layer runs (core layer 5.9): a consumer, a sync loop, a sweep. It starts once, stops
/// with a drain bounded by <see cref="Drain"/>, then disposes what it owns in the reverse of the order it took it, and
/// reports its state on its node: inactive with reason <see cref="AdapterReason.Stopping"/> from the moment it is asked
/// to stop, and unavailable if <see cref="Work"/> fails.
/// </summary>
public abstract class AdapterWorker : BackgroundService
{
    private readonly Stack<object> _owned = new();
    private int _state; // 0 = Created, 1 = Started, 2 = Stopped

    /// <summary>Creates the worker.</summary>
    /// <param name="time">The clock its drain bound and any delay it waits are measured on.</param>
    /// <param name="drain">How long a stop waits for <see cref="Work"/> to return before it disposes regardless.</param>
    /// <param name="node">The node it reports on; null when it serves no node.</param>
    protected AdapterWorker(TimeProvider time, TimeSpan drain, AdapterNode? node = null)
    {
        Time = time ?? throw new ArgumentNullException(nameof(time));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(drain, TimeSpan.Zero);
        Drain = drain;
        Node = node;
    }

    /// <summary>The node it reports on.</summary>
    public AdapterNode? Node { get; }

    /// <summary>The bound on a stop's wait for <see cref="Work"/>.</summary>
    public TimeSpan Drain { get; }

    /// <summary>The clock it runs on.</summary>
    protected TimeProvider Time { get; }

    /// <summary>The loop. Return when <paramref name="stopping"/> is cancelled, finishing the unit in hand.</summary>
    protected abstract Task Work(CancellationToken stopping);

    /// <summary>
    /// Takes <paramref name="resource"/> (an <see cref="IAsyncDisposable"/> or <see cref="IDisposable"/>) into the
    /// worker's keeping: it is disposed after the drain, after everything taken later.
    /// </summary>
    protected T Own<T>(T resource) where T : class
    {
        ArgumentNullException.ThrowIfNull(resource);
        if (resource is not (IAsyncDisposable or IDisposable))
            throw new ArgumentException($"{typeof(T).Name} is not disposable.", nameof(resource));
        lock (_owned) _owned.Push(resource);
        return resource;
    }

    /// <summary>Starts the loop; a second start, or a start after a stop, does nothing.</summary>
    public override Task StartAsync(CancellationToken cancellationToken)
        => Interlocked.CompareExchange(ref _state, 1, 0) == 0
            ? base.StartAsync(cancellationToken)
            : Task.CompletedTask;

    /// <summary>Stops the loop, waits for it up to <see cref="Drain"/>, and disposes what it owns, last taken first.</summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        // A worker stopped before it started never starts.
        if (Interlocked.Exchange(ref _state, 2) != 1) return;
        Report(NodeState.Inactive, AdapterReason.Stopping, "Draining.", null);

        try
        {
            using var bound = new CancellationTokenSource(Drain, Time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, bound.Token);
            await base.StopAsync(linked.Token).ConfigureAwait(false);
        }
        finally
        {
            await DisposeOwned().ConfigureAwait(false);
            Report(NodeState.Inactive, AdapterReason.Stopping, "Stopped.", null);
        }
    }

    /// <inheritdoc />
    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Work(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception error) when (Node is not null)
        {
            var failed = ProbeResult.From(error, "See the worker's log for the failure, and restart it once fixed.");
            Report(NodeState.Unavailable, failed.Reason!.Value, failed.Message, failed.Correction);
        }
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        base.Dispose();
        DisposeOwned().AsTask().GetAwaiter().GetResult();
        GC.SuppressFinalize(this);
    }

    private async ValueTask DisposeOwned()
    {
        while (true)
        {
            object resource;
            lock (_owned)
            {
                if (!_owned.TryPop(out resource!)) return;
            }

            if (resource is IAsyncDisposable asynchronous) await asynchronous.DisposeAsync().ConfigureAwait(false);
            else ((IDisposable)resource).Dispose();
        }
    }

    private void Report(NodeState state, AdapterReason reason, string message, string? correction)
    {
        if (Node is { } node)
            node.Graph.Moved(node, new NodeStatus(state, reason, message, correction, Time.GetUtcNow()));
    }
}
