using Koan.Core.Observability.Probes;
using System.Collections.Concurrent;

namespace Koan.Core.Observability.Health;

internal sealed class HealthAggregator(HealthAggregatorOptions options, IEnumerable<IHealthSource>? sources = null)
    : IHealthAggregator
{
    private readonly ConcurrentDictionary<string, HealthSample> _samples = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _probeLock = new();
    private DateTimeOffset _lastSnapshotAt = DateTimeOffset.MinValue;
    private long _lastBroadcastTicks;
    private readonly ConcurrentDictionary<string, List<Action<ProbeRequestedEventArgs>>> _scopedHandlers = new(StringComparer.OrdinalIgnoreCase);

    public event EventHandler<ProbeRequestedEventArgs>? ProbeRequested;

    public void RequestProbe(ProbeReason reason = ProbeReason.Manual, string? component = null, CancellationToken ct = default)
    {
        var args = new ProbeRequestedEventArgs
        {
            Component = component,
            Reason = reason,
            NotAfterUtc = DateTimeOffset.UtcNow + options.Policy.SnapshotStalenessWindow,
            CancellationToken = ct
        };

        if (component is null && reason == ProbeReason.PolicyRefresh)
        {
            // On-demand readiness refresh: callers inside the staleness window share the broadcast that
            // already filled the snapshot; concurrent callers queue behind the one in flight.
            lock (_probeLock)
            {
                var last = Volatile.Read(ref _lastBroadcastTicks);
                if (last != 0 && DateTimeOffset.UtcNow.UtcTicks - last < options.Policy.SnapshotStalenessWindow.Ticks) return;
                Dispatch(args, component);
            }
            return;
        }

        Dispatch(args, component);
    }

    private void Dispatch(ProbeRequestedEventArgs args, string? component)
    {
        // Targeted: if scoped handlers exist for the component, invoke them and skip the general event
        bool invokedScoped = false;
        if (!string.IsNullOrWhiteSpace(component))
        {
            if (_scopedHandlers.TryGetValue(component!, out var list))
            {
                Action<ProbeRequestedEventArgs>[] snapshot;
                lock (list) snapshot = list.ToArray();
                if (snapshot.Length > 0)
                {
                    invokedScoped = true;
                    foreach (var h in snapshot)
                    {
                        try { h(args); } catch { /* isolate */ }
                    }
                }
            }
        }
        else
        {
            // Broadcast: invoke all scoped handlers
            var all = _scopedHandlers.Values.ToArray();
            foreach (var list in all)
            {
                Action<ProbeRequestedEventArgs>[] snapshot;
                lock (list) snapshot = list.ToArray();
                foreach (var h in snapshot)
                {
                    try { h(args); } catch { /* isolate */ }
                }
                invokedScoped = true;
            }
        }

        // General event: raise if no targeted handlers were invoked, or when broadcast to reach generic listeners
        if (!invokedScoped || component is null)
        {
            var handlers = ProbeRequested;
            if (handlers is not null)
            {
                foreach (EventHandler<ProbeRequestedEventArgs> handler in handlers.GetInvocationList())
                {
                    try { handler(this, args); } catch { /* isolate */ }
                }
            }
        }

        if (component is null && !args.CancellationToken.IsCancellationRequested)
            Volatile.Write(ref _lastBroadcastTicks, DateTimeOffset.UtcNow.UtcTicks);
    }

    public void Push(string component, HealthStatus status, string? message = null, TimeSpan? ttl = null, IReadOnlyDictionary<string, string>? facts = null)
    {
        var now = DateTimeOffset.UtcNow;
        // Clamp message length
        if (message is not null && message.Length > options.Limits.MaxMessageLength)
            message = message.Substring(0, options.Limits.MaxMessageLength);
        // Clamp facts count and size (rough, by concatenating pairs)
        if (facts is not null)
        {
            if (facts.Count > options.Limits.MaxFactsCountPerComponent)
                facts = facts.Take(options.Limits.MaxFactsCountPerComponent).ToDictionary(k => k.Key, v => v.Value);
            var approxBytes = facts.Sum(kv => (kv.Key?.Length ?? 0) + (kv.Value?.Length ?? 0));
            if (approxBytes > options.Limits.MaxFactsBytesPerComponent)
            {
                // Trim until under budget
                var trimmed = new Dictionary<string, string>();
                foreach (var kv in facts)
                {
                    if ((trimmed.Sum(x => x.Key.Length + x.Value.Length) + kv.Key.Length + kv.Value.Length) > options.Limits.MaxFactsBytesPerComponent)
                        break;
                    trimmed[kv.Key] = kv.Value;
                }
                facts = trimmed;
            }
        }
        // TTL is honored only if provided; clamp to bounds
        TimeSpan? effectiveTtl = ttl is null ? null :
            TimeSpan.FromMilliseconds(Math.Clamp(ttl.Value.TotalMilliseconds,
                options.Ttl.MinTtl.TotalMilliseconds,
                options.Ttl.MaxTtl.TotalMilliseconds));

        var sample = new HealthSample(component, status, message, now, effectiveTtl, facts);
        _samples.AddOrUpdate(component, sample, (_, _) => sample);
        _lastSnapshotAt = now;
    }

    public HealthSnapshot GetSnapshot()
    {
        var now = DateTimeOffset.UtcNow;
        var list = new List<HealthSample>();
        foreach (var kv in _samples.ToArray())
        {
            var s = kv.Value;
            if (s.Ttl is not null && (s.TimestampUtc + s.Ttl.Value) <= now)
            {
                // TTL elapsed: represent as Unknown; keep sample to compute overall
                s = s with { Status = HealthStatus.Unknown };
                _samples.TryUpdate(kv.Key, s, kv.Value);
            }
            list.Add(s);
        }

        // Views read now: a source's samples are its state as it stands, never a pushed copy.
        foreach (var source in sources ?? []) list.AddRange(source.Samples());

        // Overall: worst state; Unknown handling via policy
        HealthStatus overall = HealthStatus.Healthy;
        foreach (var s in list)
        {
            if (options.Policy.ConsiderOnlyCriticalForOverall)
            {
                var critical = s.Facts?.TryGetValue("critical", out var v) == true && string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
                if (!critical) continue;
            }
            var status = s.Status;
            if (status == HealthStatus.Unknown)
            {
                var required = options.Policy.RequiredComponents.Any(r => string.Equals(r, s.Component, StringComparison.OrdinalIgnoreCase));
                if (options.Policy.TreatUnknownAsDegradedForRequired && required)
                    status = HealthStatus.Degraded;
                else
                    continue;
            }
            if ((int)status > (int)overall) overall = status;
        }

        return new HealthSnapshot(overall, list.OrderBy(x => x.Component).ToList(), now);
    }

    public IDisposable Subscribe(string component, Action<ProbeRequestedEventArgs> handler)
    {
        if (string.IsNullOrWhiteSpace(component)) throw new ArgumentException("Component is required", nameof(component));
        if (handler is null) throw new ArgumentNullException(nameof(handler));
        var list = _scopedHandlers.GetOrAdd(component, _ => new List<Action<ProbeRequestedEventArgs>>());
        lock (list) list.Add(handler);
        return new Unsubscriber(_scopedHandlers, component, handler);
    }

    private sealed class Unsubscriber : IDisposable
    {
        private readonly ConcurrentDictionary<string, List<Action<ProbeRequestedEventArgs>>> _map;
        private readonly string _component;
        private readonly Action<ProbeRequestedEventArgs> _handler;
        private bool _disposed;
        public Unsubscriber(ConcurrentDictionary<string, List<Action<ProbeRequestedEventArgs>>> map, string component, Action<ProbeRequestedEventArgs> handler)
        { _map = map; _component = component; _handler = handler; }
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_map.TryGetValue(_component, out var list))
            {
                lock (list) { list.RemoveAll(h => ReferenceEquals(h, _handler)); }
            }
        }
    }
}
