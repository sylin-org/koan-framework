using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Koan.Core.Context;

namespace Koan.Core.Hosting.App;

/// <summary>
/// Generic-host start hook. The host's <see cref="KoanEnvironment"/> is a constructor dependency, so its posture is
/// computed before <see cref="StartingAsync"/>, which the host runs before any hosted service's <c>StartAsync</c>
/// (ARCH-0140); a posture that cannot be read stops the boot. The host itself is already bound to the flow that built it
/// (<see cref="HostFlowBinding"/>); hosted services inherit that flow. In <see cref="StoppedAsync"/>, after every hosted
/// service has stopped, the host leaves that flow before its services are disposed.
/// </summary>
internal sealed class AppHostBinderHostedService(
    KoanEnvironment environment,
    KoanContextCarrierRegistry? contextCarriers = null,
    HostFlowBinding? binding = null) : IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken)
    {
        // Force validation of this host's carrier composition before application work starts. The registry itself is
        // host-owned; resolving it here does not attach logical-flow context to the host.
        _ = contextCarriers;
        _ = environment;
        return Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken)
    {
        // Taken at construction: a host whose provider is already disposed still stops cleanly.
        binding?.Dispose();
        return Task.CompletedTask;
    }
}
