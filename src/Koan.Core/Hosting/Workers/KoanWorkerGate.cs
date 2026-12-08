using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Core.Hosting.Workers;

/// <summary>
/// The one way a periodic worker reaches the host's lifecycle. When the host's workers are off
/// (<see cref="KoanWorkersOptions.Enabled"/>), it starts nothing and never constructs the worker; otherwise it
/// resolves the worker's singleton and forwards start and stop to it.
/// </summary>
public sealed class KoanWorkerGate<TWorker> : IHostedService
    where TWorker : class, IHostedService
{
    private readonly IServiceProvider _services;
    private readonly IOptions<KoanWorkersOptions> _options;
    private TWorker? _started;

    /// <summary>Creates the gate over the host's worker switch.</summary>
    public KoanWorkerGate(IServiceProvider services, IOptions<KoanWorkersOptions> options)
    {
        _services = services;
        _options = options;
    }

    /// <summary>Starts the worker when the host's workers are on.</summary>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_options.Value.Enabled) return Task.CompletedTask;
        var worker = _services.GetRequiredService<TWorker>();
        _started = worker;
        return worker.StartAsync(cancellationToken);
    }

    /// <summary>Stops the worker if this gate started it.</summary>
    public Task StopAsync(CancellationToken cancellationToken)
        => _started is { } worker ? worker.StopAsync(cancellationToken) : Task.CompletedTask;
}
