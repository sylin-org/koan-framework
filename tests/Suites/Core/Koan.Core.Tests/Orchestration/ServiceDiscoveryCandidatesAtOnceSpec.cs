using System.Collections.Concurrent;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Services;
using Koan.Core.Routes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Koan.Tests.Core.Unit.Orchestration;

/// <summary>
/// Discovery probes every candidate at once and decides in priority order: a host waits about as long as its slowest
/// deciding candidate, not their sum, a better candidate still wins over a faster one, and the candidates no longer
/// deciding are cancelled. Time is a fake clock the spec advances; each probe signals when it is waiting on it.
/// </summary>
public sealed class ServiceDiscoveryCandidatesAtOnceSpec
{
    private const string First = "tcp://first:5555";
    private const string Second = "tcp://second:5555";
    private static readonly TimeSpan Slow = TimeSpan.FromMilliseconds(600);

    // A failure bound only: nothing in a passing run waits this long.
    private static readonly TimeSpan FailureBound = TimeSpan.FromSeconds(30);

    [KoanService(ServiceKind.Database, shortCode: "atonce", name: "AtOnce",
        Scheme = "tcp", Host = "container-host", EndpointPort = 5555,
        LocalScheme = "tcp", LocalHost = "localhost", LocalPort = 5555)]
    private sealed class AtOnceFactory { }

    [Fact(DisplayName = "a slow failing first candidate and a slow second one finish in about one candidate's time")]
    public async Task Candidates_are_probed_at_once()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new FakeTimeProvider();
        var adapter = new DelayAdapter(time)
        {
            Routes =
            {
                [First] = (Slow, false),
                [Second] = (Slow, true)
            }
        };

        var discovery = adapter.Discover(Context(time, First, Second), ct);

        // Both are waiting on the clock before it moves, so neither waited for the other: in turn they would need two delays.
        await adapter.Waiting(First).WaitAsync(FailureBound, ct);
        await adapter.Waiting(Second).WaitAsync(FailureBound, ct);
        var before = time.GetUtcNow();

        time.Advance(Slow);
        var result = await discovery.WaitAsync(FailureBound, ct);

        result.IsSuccessful.Should().BeTrue();
        result.ServiceUrl.Should().Be(Second);
        (time.GetUtcNow() - before).Should().Be(Slow, "one candidate's delay was all the time it needed");
    }

    [Fact(DisplayName = "a slow better candidate wins over a fast one, and a candidate no longer deciding is cancelled")]
    public async Task Priority_wins_and_the_rest_are_cancelled()
    {
        const string third = "tcp://third:5555";
        var ct = TestContext.Current.CancellationToken;
        var time = new FakeTimeProvider();
        var adapter = new DelayAdapter(time)
        {
            Routes =
            {
                [First] = (Slow, true),
                [Second] = (TimeSpan.Zero, true),
                [third] = (TimeSpan.FromSeconds(30), true)
            }
        };

        var discovery = adapter.Discover(Context(time, First, Second, third), ct);

        await adapter.Waiting(First).WaitAsync(FailureBound, ct);
        await adapter.Waiting(Second).WaitAsync(FailureBound, ct);
        await adapter.Waiting(third).WaitAsync(FailureBound, ct);

        time.Advance(Slow);
        var result = await discovery.WaitAsync(FailureBound, ct);

        result.ServiceUrl.Should().Be(First, "the better candidate wins although the second answered first");
        adapter.Tokens[third].IsCancellationRequested.Should().BeTrue("the third is cancelled once the first decides");
    }

    private static DiscoveryContext Context(TimeProvider time, params string[] routes) => new()
    {
        OrchestrationMode = OrchestrationMode.Standalone,
        RequireHealthValidation = true,
        HealthCheckTimeout = TimeSpan.FromSeconds(60),
        Time = time,
        PlannedCandidates = routes.Select((route, i) => new DiscoveryCandidate(route, $"planned-{i}", i + 1)).ToArray(),
        PlannedCandidateMode = DiscoveryCandidateMode.Automatic
    };

    // A host's adapter scan that finds it builds one with no routes, as it does the other specs' adapters.
    private sealed class DelayAdapter(TimeProvider time)
        : ServiceDiscoveryAdapterBase(new ConfigurationBuilder().Build(), NullLogger<DelayAdapter>.Instance)
    {
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _waiting = new();

        public DelayAdapter() : this(TimeProvider.System) { }

        public Dictionary<string, (TimeSpan Delay, bool Reachable)> Routes { get; } = [];
        public ConcurrentDictionary<string, CancellationToken> Tokens { get; } = new();
        public override string ServiceName => "atonce";
        protected override Type GetFactoryType() => typeof(AtOnceFactory);

        /// <summary>Completes once the probe of <paramref name="route"/> is waiting on the clock.</summary>
        public Task Waiting(string route) => Signal(route).Task;

        public override async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
        {
            if (!Routes.TryGetValue(route, out var answer))
                return ProbeResult.Failed(AdapterReason.Unreachable, "nothing there", "start it");

            Tokens[route] = ct;
            var delay = Task.Delay(answer.Delay, time, ct);
            Signal(route).TrySetResult();
            await delay;

            return answer.Reachable
                ? ProbeResult.Reached("answered")
                : ProbeResult.Failed(AdapterReason.Unreachable, "refused the connection", "start it");
        }

        private TaskCompletionSource Signal(string route)
            => _waiting.GetOrAdd(route, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    }
}
