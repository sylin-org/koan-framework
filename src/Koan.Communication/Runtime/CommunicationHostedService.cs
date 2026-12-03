using Microsoft.Extensions.Hosting;

using Koan.Communication.Signals;

namespace Koan.Communication.Runtime;

/// <summary>Starts each elected adapter's binding host, then the framework signals; stops them in reverse.</summary>
internal sealed class CommunicationHostedService(
    CommunicationRouter router,
    IFrameworkSignalPublisher frameworkSignals) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var host in router.Hosts)
            await host.StartAsync(cancellationToken).ConfigureAwait(false);
        await frameworkSignals.Start(cancellationToken).ConfigureAwait(false);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await frameworkSignals.Stop(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            var hosts = router.Hosts;
            for (var i = hosts.Count - 1; i >= 0; i--)
                await hosts[i].StopAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
