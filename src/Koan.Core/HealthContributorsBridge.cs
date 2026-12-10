using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using Koan.Core.Observability.Health;
using Koan.Core.Observability.Probes;

namespace Koan.Core;

/// Bridges legacy IHealthContributor checks into the push-first IHealthAggregator.
/// Subscribes targeted handlers per contributor name and also listens to broadcast probes.
internal sealed class HealthContributorsBridge : IHostedService
{
    private readonly IHealthRegistry _registry;
    private readonly Koan.Core.Observability.Health.IHealthAggregator _agg;
    private readonly List<IDisposable> _subscriptions = new();
    // Identity is the contributor instance: a later contributor sharing a Name is a different contributor.
    // Probe threads read while Start adds and Stop clears, so the set is a concurrent one.
    private readonly ConcurrentDictionary<IHealthContributor, byte> _subscribed = new(ReferenceEqualityComparer.Instance);

    public HealthContributorsBridge(IHealthRegistry registry, Koan.Core.Observability.Health.IHealthAggregator agg)
    { _registry = registry; _agg = agg; }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Targeted subscriptions per contributor name
        foreach (var c in _registry.All)
        {
            // Run checks synchronously for predictable readiness updates
            var unsub = _agg.Subscribe(c.Name, args => { RunContributorSync(c, args.CancellationToken); });
            _subscriptions.Add(unsub);
            _subscribed[c] = 0;
        }
        // Fallback: listen to broadcast events to run all contributors when no specific targeting is used
        _agg.ProbeRequested += OnProbeRequested;
        return Task.CompletedTask;

    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _agg.ProbeRequested -= OnProbeRequested;
        // Dispose subscriptions using a snapshot to avoid modifying the collection while iterating
        var snapshot = _subscriptions.ToArray();
        foreach (var d in snapshot) { try { d.Dispose(); } catch { /* best-effort */ } }
        _subscriptions.Clear();
        _subscribed.Clear();
        return Task.CompletedTask;
    }

    private void OnProbeRequested(object? sender, ProbeRequestedEventArgs e)
    {
        if (e.Component is not null) return; // targeted handled via scoped subscription
        // A broadcast already reached every scoped subscription; only contributors registered after start remain.
        foreach (var c in _registry.All)
        {
            if (_subscribed.ContainsKey(c)) continue;
            // Synchronous to ensure snapshot reflects latest results when requested
            RunContributorSync(c, e.CancellationToken);
        }
    }

    private void RunContributorSync(IHealthContributor c, CancellationToken ct)
    {
        try
        {
            var report = c.Check(ct).GetAwaiter().GetResult();
            var status = report.State switch
            {
                HealthState.Healthy => HealthStatus.Healthy,
                HealthState.Degraded => HealthStatus.Degraded,
                HealthState.Unhealthy => HealthStatus.Unhealthy,
                _ => HealthStatus.Unknown
            };

            IReadOnlyDictionary<string, string>? facts = null;
            if (report.Data is not null && report.Data.Count > 0)
            {
                var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in report.Data)
                {
                    if (kv.Value is null) continue;
                    dict[kv.Key] = kv.Value?.ToString() ?? "";
                }
                facts = dict;
            }

            var enriched = facts is null ? new Dictionary<string, string>() : new Dictionary<string, string>(facts);
            enriched["critical"] = c.IsCritical ? "true" : "false";
            _agg.Push(c.Name, status, report.Description, ttl: null, facts: enriched);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Host/request cancellation is not a component-health failure.
        }
        catch
        {
            _agg.Push(c.Name, HealthStatus.Unhealthy, "exception during health check");
        }
    }
}
