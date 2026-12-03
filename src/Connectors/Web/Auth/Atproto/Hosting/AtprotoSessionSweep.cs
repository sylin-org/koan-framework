using Koan.Core.Hosting.App;
using Koan.Core.Nodes;
using Koan.Web.Auth.Connector.Atproto.Infrastructure;
using Koan.Web.Auth.Connector.Atproto.Storage;
using Microsoft.Extensions.Logging;

namespace Koan.Web.Auth.Connector.Atproto.Hosting;

/// <summary>
/// Removes expired pending authorizations and ends expired sessions, a bounded page at a time, once the provider's node
/// (<c>auth:atproto</c>) serves and then every <see cref="Constants.SweepInterval"/> while it does: a provider that
/// cannot serve touches no storage. The host starts and drains it as a worker on that node. Every process sharing the
/// store may sweep; a row two of them reach is removed once.
/// </summary>
internal sealed class AtprotoSessionSweep(AtprotoSessionStore store, AdapterNode node, TimeProvider time,
    IServiceProvider services, ILogger<AtprotoSessionSweep> logger) : AdapterWorker(time, Constants.SweepDrain, node)
{
    protected override async Task Work(CancellationToken stopping)
    {
        // The first sweep waits for the node to serve; one that cannot serve yet waits for the next interval.
        try { await Node!.Ready(stopping); }
        catch (Exception) when (!stopping.IsCancellationRequested) { }

        while (!stopping.IsCancellationRequested)
        {
            if (Node!.Status.Serves)
            {
                try
                {
                    // The rows are this host's, whichever host the process last bound.
                    using var host = AppHost.PushScope(services);
                    await store.Sweep(Time.GetUtcNow(), Constants.SweepPageSize, stopping);
                }
                catch (Exception error) when (!stopping.IsCancellationRequested)
                {
                    logger.LogError(error, "The AT session sweep failed; it runs again at its next interval.");
                }
            }

            await Task.Delay(Constants.SweepInterval, Time, stopping);
        }
    }
}
