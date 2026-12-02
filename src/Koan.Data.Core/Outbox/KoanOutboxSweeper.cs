using Koan.Core.Hosting.App;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Data.Core.Outbox;

/// <summary>
/// Background sweeper that recovers and retries pending <see cref="KoanOutboxEntry"/> rows.
/// </summary>
internal sealed class KoanOutboxSweeper(
    IKoanOutboxProcessor processor,
    IOptions<OutboxOptions> options,
    TimeProvider? clock = null,
    IHostApplicationLifetime? lifetime = null,
    ILogger<KoanOutboxSweeper>? logger = null,
    IConfiguration? configuration = null,
    IServiceProvider? services = null) : BackgroundService
{
    private static readonly TimeSpan LongestWait = TimeSpan.FromDays(45);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var backgroundServicesEnabled = configuration?.GetValue("Koan:BackgroundServices:Enabled", true) ?? true;
        if (!options.Value.EnableSweeper || options.Value.Mode == OutboxMode.Disabled || !backgroundServicesEnabled)
        {
            if (!backgroundServicesEnabled)
            {
                logger?.LogInformation("[Koan.Data.Outbox] background sweeper disabled via configuration");
            }
            return;
        }

        if (lifetime is not null && !lifetime.ApplicationStarted.IsCancellationRequested)
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var startedReg = lifetime.ApplicationStarted.Register(static s => ((TaskCompletionSource)s!).TrySetResult(), started);
            using var stopReg = stoppingToken.Register(static (s, ct) => ((TaskCompletionSource)s!).TrySetCanceled(ct), started);
            try
            {
                await started.Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }

        if (IsOutboxReadOnly(services))
        {
            logger?.LogInformation("[Koan.Data.Outbox] background sweeper skipped because outbox storage policy is ReadOnly");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            if (options.Value.EnableSweeper && options.Value.Mode != OutboxMode.Disabled)
            {
                try
                {
                    await processor.FlushPendingAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger?.LogError(ex, "Koan outbox sweeper iteration failed; will retry on next sweep interval.");
                }
            }

            var interval = options.Value.SweepInterval;
            if (interval <= TimeSpan.Zero) interval = TimeSpan.FromSeconds(15);

            try
            {
                for (var remaining = interval; remaining > TimeSpan.Zero; remaining -= Chunk(remaining))
                {
                    await Task.Delay(Chunk(remaining), _clock, stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private static bool IsOutboxReadOnly(IServiceProvider? services)
    {
        if (services is null) return false;
        try
        {
            using var hostScope = AppHost.PushScope(services);
            return Data<KoanOutboxEntry, string>.StoragePolicy.ReadOnly;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static TimeSpan Chunk(TimeSpan period) => period > LongestWait ? LongestWait : period;
}
