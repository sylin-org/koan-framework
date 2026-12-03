using Koan.Cache.Abstractions.Stores;
using Koan.Core.Nodes;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Koan.Cache.Topology;

/// <summary>
/// The layer's expiry sweep (cache T5) over one store that keeps records past their instant: on the host clock, every
/// <see cref="Every"/> while the store's node serves, it removes what has expired. A failure the store's map knows
/// counts against the store, as any call does, and the next sweep follows <see cref="Retry"/>; one it does not know
/// ends the sweep and leaves the store's node unavailable (<see cref="AdapterWorker"/>). A stop waits at most
/// <see cref="StopWithin"/> for the sweep in hand.
/// </summary>
internal sealed class ExpirySweep(StoreTier tier, IExpirySweep sweep, AdapterNode node, TimeProvider time, ILogger logger)
    : AdapterWorker(time, StopWithin, node)
{
    /// <summary>How often a store is swept.</summary>
    internal static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    /// <summary>How long a stop waits for the sweep in hand.</summary>
    internal static readonly TimeSpan StopWithin = TimeSpan.FromSeconds(5);

    /// <summary>When to sweep again after a sweep the store failed: sooner, then back to <see cref="Every"/>.</summary>
    internal static readonly RetrySchedule Retry = new() { FirstDelay = TimeSpan.FromSeconds(5), MaxDelay = Every };

    protected override async Task Work(CancellationToken stopping)
    {
        var failed = 0;
        while (!stopping.IsCancellationRequested)
        {
            await Task.Delay(failed == 0 ? Every : Retry.Delay(failed) ?? Every, Time, stopping).ConfigureAwait(false);
            if (!await tier.Serves(stopping).ConfigureAwait(false)) continue;
            try
            {
                var removed = await sweep.RemoveExpired(Time.GetUtcNow(), stopping).ConfigureAwait(false);
                failed = 0;
                if (removed > 0)
                    logger.LogDebug("Koan.Cache: swept {Count} expired records from store '{Store}'.", removed, tier.Store.Name);
            }
            catch (Exception error) when (tier.Absorbs(error))
            {
                failed++;
            }
        }
    }
}

/// <summary>Stops the layer's expiry sweeps with the host. They start when their store's node is attached.</summary>
internal sealed class ExpirySweeps(LayeredCache layer) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => layer.Stop(cancellationToken);
}
