using Microsoft.Extensions.Hosting;

namespace Koan.Core.Nodes;

/// <summary>
/// The startup trigger. In the host's starting phase, before the startup report is built, it composes the graph (so
/// the report shows every node's composed state), then starts every node's run in the background: reach and later
/// tiers never block boot (ARCH-0151 §11).
/// </summary>
internal sealed class AdapterGraphStartup(AdapterGraph graph) : IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken)
    {
        _ = graph.Start();
        return Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    // Stops the pipeline first, and waits for the steps still running, so none outlives the services it uses.
    public Task StoppingAsync(CancellationToken cancellationToken) => graph.Stop(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
