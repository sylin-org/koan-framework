using Koan.Core;
using Koan.Core.Observability.Health;
using Koan.Core.Observability.Probes;

namespace Koan.Tests.Core.Unit.Specs.Health;

public sealed class ReadinessProbeCoalescingSpec
{
    [Fact]
    public async Task A_burst_of_readiness_refreshes_runs_each_contributor_once_per_staleness_window()
    {
        var contributor = new CountingContributor("db");
        var aggregator = new HealthAggregator(new HealthAggregatorOptions());
        var bridge = new HealthContributorsBridge(new ListRegistry(contributor), aggregator);
        await bridge.StartAsync(TestContext.Current.CancellationToken);

        var burst = Enumerable.Range(0, 20)
            .Select(_ => Task.Run(() => aggregator.RequestProbe(ProbeReason.PolicyRefresh, component: null), TestContext.Current.CancellationToken));
        await Task.WhenAll(burst);
        await bridge.StopAsync(TestContext.Current.CancellationToken);

        contributor.CallCount.Should().Be(1, "concurrent readiness requests share one refresh and the snapshot serves the rest");
        aggregator.GetSnapshot().Components.Should().ContainSingle(c => c.Component == "db");
    }

    [Fact]
    public async Task A_readiness_refresh_after_the_staleness_window_runs_the_contributor_again()
    {
        var contributor = new CountingContributor("db");
        var options = new HealthAggregatorOptions();
        options.Policy.SnapshotStalenessWindow = TimeSpan.FromMilliseconds(50);
        var aggregator = new HealthAggregator(options);
        var bridge = new HealthContributorsBridge(new ListRegistry(contributor), aggregator);
        await bridge.StartAsync(TestContext.Current.CancellationToken);

        aggregator.RequestProbe(ProbeReason.PolicyRefresh, component: null);
        await Task.Delay(TimeSpan.FromMilliseconds(120), TestContext.Current.CancellationToken);
        aggregator.RequestProbe(ProbeReason.PolicyRefresh, component: null);
        await bridge.StopAsync(TestContext.Current.CancellationToken);

        contributor.CallCount.Should().Be(2);
    }

    private sealed class ListRegistry(params IHealthContributor[] contributors) : IHealthRegistry
    {
        private readonly List<IHealthContributor> _contributors = [.. contributors];

        public void Add(IHealthContributor contributor) => _contributors.Add(contributor);

        public IReadOnlyCollection<IHealthContributor> All => _contributors;
    }

    private sealed class CountingContributor(string name) : IHealthContributor
    {
        private int _callCount;

        public string Name { get; } = name;
        public bool IsCritical => true;
        public int CallCount => Volatile.Read(ref _callCount);

        public async Task<HealthReport> Check(CancellationToken ct = default)
        {
            Interlocked.Increment(ref _callCount);
            await Task.Delay(TimeSpan.FromMilliseconds(20), ct);
            return new HealthReport(Name, HealthState.Healthy, "ok", null, null);
        }
    }
}
