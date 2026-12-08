using Koan.Core.Hosting.Bootstrap;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Koan.Core.Hosting.Runtime;

/// <summary>
/// Runs runtime discovery for every generic host; AppRuntime keeps duplicate hosting calls idempotent. Discovery runs in
/// <see cref="StartingAsync"/>, after the host is attached and before any hosted service's <c>StartAsync</c>, whatever
/// order the application registered its hosted services in (ARCH-0140). Before discovery, <see cref="KoanBootGate"/>
/// refuses to start a host composed from manifest-loader failures unless the host's configuration admits a lenient boot.
/// </summary>
internal sealed class AppRuntimeHostedService(
    IAppRuntime runtime,
    KoanBootstrapSnapshot? bootstrap = null,
    IConfiguration? configuration = null) : IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        KoanBootGate.Admit(bootstrap, configuration);
        runtime.Discover();
        runtime.Start();
        return Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
