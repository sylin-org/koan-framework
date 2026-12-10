using Koan.Core;
using Koan.Core.Observability.Health;
using Koan.Core.Observability.Probes;

namespace Koan.Tests.Core.Unit.Specs.Health;

public sealed class HealthContributorsBridgeIdentitySpec
{
    [Fact]
    public async Task Broadcast_probe_runs_a_contributor_registered_after_start_even_when_it_shares_a_subscribed_name()
    {
        var first = new CountingContributor("database");
        var registry = new HealthRegistry(new[] { first });
        var aggregator = new RecordingAggregator();
        var bridge = new HealthContributorsBridge(registry, aggregator);

        await bridge.StartAsync(CancellationToken.None);
        var late = new CountingContributor("database");
        registry.Add(late);

        aggregator.RaiseBroadcast();

        late.Checks.Should().Be(1, "identity is the contributor instance, not its name");
        first.Checks.Should().Be(0, "the scoped subscription owns the first contributor, not the broadcast");

        await bridge.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Broadcast_probe_skips_a_contributor_already_covered_by_its_scoped_subscription()
    {
        var first = new CountingContributor("database");
        var registry = new HealthRegistry(new[] { first });
        var aggregator = new RecordingAggregator();
        var bridge = new HealthContributorsBridge(registry, aggregator);

        await bridge.StartAsync(CancellationToken.None);
        aggregator.RaiseBroadcast();

        first.Checks.Should().Be(0);

        await bridge.StopAsync(CancellationToken.None);
    }

    private sealed class CountingContributor(string name) : IHealthContributor
    {
        private int _checks;
        public int Checks => Volatile.Read(ref _checks);
        public string Name { get; } = name;
        public bool IsCritical => false;

        public Task<HealthReport> Check(CancellationToken ct = default)
        {
            Interlocked.Increment(ref _checks);
            return Task.FromResult(new HealthReport(Name, HealthState.Healthy, null, null, null));
        }
    }

    private sealed class RecordingAggregator : IHealthAggregator
    {
        public event EventHandler<ProbeRequestedEventArgs>? ProbeRequested;

        public void RaiseBroadcast()
            => ProbeRequested?.Invoke(this, new ProbeRequestedEventArgs { CancellationToken = CancellationToken.None });

        public IDisposable Subscribe(string component, Action<ProbeRequestedEventArgs> handler) => new Noop();

        public void RequestProbe(ProbeReason reason = ProbeReason.Manual, string? component = null, CancellationToken ct = default)
        {
        }

        public void Push(string component, HealthStatus status, string? message = null, TimeSpan? ttl = null, IReadOnlyDictionary<string, string>? facts = null)
        {
        }

        public HealthSnapshot GetSnapshot() => throw new NotSupportedException();

        private sealed class Noop : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
