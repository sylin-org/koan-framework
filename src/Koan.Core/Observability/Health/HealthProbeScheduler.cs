using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Koan.Core.Logging;
using Koan.Core.Observability.Probes;

namespace Koan.Core.Observability.Health;

/// <summary>
/// Hosted scheduler that invites contributors to publish status near TTL expiry.
/// Operates in quantized windows, applies uniform jitter, and coalesces probes within a bucket.
/// </summary>
internal sealed class HealthProbeScheduler : BackgroundService
{
    private readonly ILogger<HealthProbeScheduler> _logger;
    private readonly IHealthAggregator _agg;
    private readonly HealthAggregatorOptions _opt;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastInvited = new(StringComparer.OrdinalIgnoreCase);
    private readonly Random _rng = new();
    private static readonly DateTimeOffset Epoch = DateTimeOffset.UnixEpoch;

    public HealthProbeScheduler(
        ILogger<HealthProbeScheduler> logger,
        IHealthAggregator agg,
        HealthAggregatorOptions opt,
        IHostApplicationLifetime lifetime)
    {
        _logger = logger;
        _agg = agg;
        _opt = opt;
        _lifetime = lifetime;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_opt.Enabled)
        {
            KoanLog.HealthInfo(_logger, LogActions.Scheduler, LogOutcomes.Disabled);
            return;
        }

        // Detach from any caller SynchronizationContext (e.g. synchronous StartKoan/Dispose on xUnit threads)
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

        // Defer scheduler start until the application has signaled ApplicationStarted
        if (!_lifetime.ApplicationStarted.IsCancellationRequested)
        {
            KoanLog.HealthDebug(_logger, LogActions.Scheduler, "waiting-start");
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, _lifetime.ApplicationStarted);
                await Task.Delay(Timeout.InfiniteTimeSpan, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (OperationCanceledException) { /* started */ }
        }

        var window = _opt.Scheduler.QuantizationWindow;
        if (window <= TimeSpan.Zero) window = TimeSpan.FromSeconds(2);

        KoanLog.HealthInfo(_logger, LogActions.Scheduler, "started",
            ("window", window),
            ("jitterPercent", _opt.Scheduler.JitterPercent * 100));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(window, stoppingToken).ConfigureAwait(false);
                if (!_opt.Scheduler.EnableTtlScheduling) continue;

                var now = DateTimeOffset.UtcNow;
                var snapshot = _agg.GetSnapshot();
                var dueComponents = new List<string>();

                foreach (var component in snapshot.Components)
                {
                    if (component.Ttl is null) continue;

                    var ttl = component.Ttl.Value;
                    var baseLead = ComputeRefreshLead(ttl, _opt);
                    var jitter = ComputeJitter(baseLead, _opt);
                    var offsetMs = (jitter.TotalMilliseconds <= 0) ? 0 : (_rng.NextDouble() * 2.0 - 1.0) * jitter.TotalMilliseconds;
                    var inviteAt = component.TimestampUtc + ttl - baseLead + TimeSpan.FromMilliseconds(offsetMs);

                    var bucketTime = QuantizeCeil(inviteAt, window);

                    if (bucketTime <= now && AllowedByGap(component.Component, now))
                    {
                        dueComponents.Add(component.Component);
                    }
                }

                if (dueComponents.Count == 0) continue;

                if (dueComponents.Count >= _opt.Scheduler.BroadcastThreshold)
                {
                    _agg.RequestProbe(ProbeReason.TtlExpiry, component: null, stoppingToken);
                    KoanLog.HealthDebug(_logger, LogActions.Scheduler, "broadcast",
                        ("count", dueComponents.Count));
                }
                else
                {
                    foreach (var component in dueComponents)
                    {
                        _agg.RequestProbe(ProbeReason.TtlExpiry, component, stoppingToken);
                    }
                }

                var stamp = DateTimeOffset.UtcNow;
                foreach (var component in dueComponents) _lastInvited[component] = stamp;

                if (dueComponents.Count > _opt.Scheduler.MaxComponentsPerBucket)
                {
                    await Task.Delay(_opt.Scheduler.MinInterBucketGap, stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                KoanLog.HealthWarning(_logger, LogActions.Scheduler, "loop-error",
                    ("error", ex.Message));
            }
        }
        KoanLog.HealthInfo(_logger, LogActions.Scheduler, "stopped");
    }

    private static TimeSpan ComputeRefreshLead(TimeSpan ttl, HealthAggregatorOptions opt)
    {
        var refreshPercent = Math.Clamp(opt.Scheduler.RefreshLeadPercent, 0, 1);
        var percent = TimeSpan.FromMilliseconds(ttl.TotalMilliseconds * refreshPercent);
        var lead = percent > opt.Scheduler.RefreshLeadAbsoluteMin ? percent : opt.Scheduler.RefreshLeadAbsoluteMin;
        if (opt.Scheduler.QuantizationWindow < lead) lead = opt.Scheduler.QuantizationWindow;
        return lead;
    }

    private static TimeSpan ComputeJitter(TimeSpan baseLead, HealthAggregatorOptions opt)
    {
        var pct = Math.Abs(opt.Scheduler.JitterPercent);
        var jitter = TimeSpan.FromMilliseconds(baseLead.TotalMilliseconds * pct);
        if (jitter < opt.Scheduler.JitterAbsoluteMin) jitter = opt.Scheduler.JitterAbsoluteMin;
        return jitter;
    }

    private static DateTimeOffset QuantizeCeil(DateTimeOffset value, TimeSpan window)
    {
        var ms = (value - Epoch).TotalMilliseconds / window.TotalMilliseconds;
        var ceil = Math.Ceiling(ms);
        return Epoch + TimeSpan.FromMilliseconds(ceil * window.TotalMilliseconds);
    }

    private bool AllowedByGap(string component, DateTimeOffset now)
    {
        if (!_lastInvited.TryGetValue(component, out var last)) return true;
        return (now - last) >= _opt.Scheduler.MinComponentGap;
    }

    private static class LogActions
    {
        public const string Scheduler = "health.scheduler";
    }

    private static class LogOutcomes
    {
        public const string Disabled = "disabled";
    }
}
