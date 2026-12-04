using System.Collections.Concurrent;
using System.Diagnostics;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Services;
using Koan.Core.Routes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.Tests.Core.Unit.Orchestration;

/// <summary>
/// Discovery probes every candidate at once and decides in priority order: a host waits about as long as its slowest
/// deciding candidate, not their sum, a better candidate still wins over a faster one, and the candidates no longer
/// deciding are cancelled.
/// </summary>
public sealed class ServiceDiscoveryCandidatesAtOnceSpec
{
    private const string First = "tcp://first:5555";
    private const string Second = "tcp://second:5555";
    private static readonly TimeSpan Slow = TimeSpan.FromMilliseconds(600);

    [KoanService(ServiceKind.Database, shortCode: "atonce", name: "AtOnce",
        Scheme = "tcp", Host = "container-host", EndpointPort = 5555,
        LocalScheme = "tcp", LocalHost = "localhost", LocalPort = 5555)]
    private sealed class AtOnceFactory { }

    [Fact(DisplayName = "a slow failing first candidate and a slow second one finish in about one candidate's time")]
    public async Task Candidates_are_probed_at_once()
    {
        var adapter = new DelayAdapter
        {
            Routes =
            {
                [First] = (Slow, false),
                [Second] = (Slow, true)
            }
        };

        var watch = Stopwatch.StartNew();
        var result = await adapter.Discover(Context(First, Second), TestContext.Current.CancellationToken);
        watch.Stop();

        result.IsSuccessful.Should().BeTrue();
        result.ServiceUrl.Should().Be(Second);
        watch.Elapsed.Should().BeLessThan(Slow * 1.8, "in turn the two would take twice the time");
    }

    [Fact(DisplayName = "a slow better candidate wins over a fast one, and a candidate no longer deciding is cancelled")]
    public async Task Priority_wins_and_the_rest_are_cancelled()
    {
        const string third = "tcp://third:5555";
        var adapter = new DelayAdapter
        {
            Routes =
            {
                [First] = (Slow, true),
                [Second] = (TimeSpan.Zero, true),
                [third] = (TimeSpan.FromSeconds(30), true)
            }
        };

        var watch = Stopwatch.StartNew();
        var result = await adapter.Discover(Context(First, Second, third), TestContext.Current.CancellationToken);
        watch.Stop();

        result.ServiceUrl.Should().Be(First, "the better candidate wins although the second answered first");
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10), "the third is cancelled once the first decides");
        adapter.Tokens[third].IsCancellationRequested.Should().BeTrue();
    }

    private static DiscoveryContext Context(params string[] routes) => new()
    {
        OrchestrationMode = OrchestrationMode.Standalone,
        RequireHealthValidation = true,
        HealthCheckTimeout = TimeSpan.FromSeconds(60),
        PlannedCandidates = routes.Select((route, i) => new DiscoveryCandidate(route, $"planned-{i}", i + 1)).ToArray(),
        PlannedCandidateMode = DiscoveryCandidateMode.Automatic
    };

    // Parameterless, so a host's adapter scan that finds it builds one with no routes, as it does the other specs' adapters.
    private sealed class DelayAdapter()
        : ServiceDiscoveryAdapterBase(new ConfigurationBuilder().Build(), NullLogger<DelayAdapter>.Instance)
    {
        public Dictionary<string, (TimeSpan Delay, bool Reachable)> Routes { get; } = [];
        public ConcurrentDictionary<string, CancellationToken> Tokens { get; } = new();
        public override string ServiceName => "atonce";
        protected override Type GetFactoryType() => typeof(AtOnceFactory);

        public override async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
        {
            if (!Routes.TryGetValue(route, out var answer))
                return ProbeResult.Failed(AdapterReason.Unreachable, "nothing there", "start it");

            Tokens[route] = ct;
            await Task.Delay(answer.Delay, ct);

            return answer.Reachable
                ? ProbeResult.Reached("answered")
                : ProbeResult.Failed(AdapterReason.Unreachable, "refused the connection", "start it");
        }
    }
}
