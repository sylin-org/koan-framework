using Koan.Core.Nodes;
using Microsoft.Extensions.Logging;

namespace Koan.Storage.Replication;

/// <summary>
/// Pushes every replicated store's journal to its durable tier (ARCH-0151, storage layer 7; core 5.9): every
/// <see cref="ReplicatedStorageProvider.Interval"/> on the host's clock, a pass over each replicated node that serves,
/// and a recheck of a node whose durable tier began or stopped refusing changes, so its sync step shows it. On stop,
/// each manifest is saved within the drain. A pass that fails is logged and the next one runs.
/// </summary>
internal sealed class ReplicaSync(AdapterGraph graph, TimeProvider time, ILogger<ReplicaSync> logger)
    : AdapterWorker(time, TimeSpan.FromSeconds(5))
{
    protected override async Task Work(CancellationToken stopping)
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                await Task.Delay(ReplicatedStorageProvider.Interval, Time, stopping).ConfigureAwait(false);
                foreach (var (node, replica) in Replicas())
                {
                    if (!node.Status.Serves) continue;
                    try
                    {
                        if (await replica.Sync(stopping).ConfigureAwait(false))
                            await node.Recheck(stopping).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!stopping.IsCancellationRequested)
                    {
                        logger.LogWarning(ex, "Replicated: a sync pass of '{Node}' failed; the next pass runs in {Interval}",
                            node.Id, ReplicatedStorageProvider.Interval);
                    }
                }
            }
        }
        finally
        {
            foreach (var (_, replica) in Replicas())
                await replica.Save(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private IEnumerable<(AdapterNode Node, ReplicatedStorageProvider Replica)> Replicas()
        => graph.Nodes
            .Where(static node => node.Declaration.Owner is ReplicatedStorageProvider)
            .Select(static node => (node, (ReplicatedStorageProvider)node.Declaration.Owner!))
            .ToArray();
}
