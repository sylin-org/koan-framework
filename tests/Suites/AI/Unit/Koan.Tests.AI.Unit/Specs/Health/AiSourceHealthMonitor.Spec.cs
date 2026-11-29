using System.Collections.Concurrent;
using System.Net;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Routing;
using Koan.AI.Contracts.Sources;
using Koan.AI.Health;
using Koan.AI.Sources;
using Koan.Core.Observability.Health;
using Koan.Tests.AI.Unit.Specs.Resilience;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Koan.Tests.AI.Unit.Specs.Health;

/// <summary>
/// AiSourceHealthMonitor honors <see cref="AiOptions.HealthProbeIntervalSeconds"/>: zero or negative disables the
/// monitor outright (no wait, no timer, no probe; members stay Unknown), a positive value probes on that interval.
/// The clock fires every timer at once, so any wait the monitor schedules elapses immediately - time effectively
/// runs arbitrarily far past the old 30-second fallback without any real sleeping.
/// </summary>
[Trait("ADR", "AI-0015")]
[Trait("Category", "Unit")]
public sealed class AiSourceHealthMonitorSpec
{
    private const string SourceName = "ollama";
    private const string MemberName = "ollama::gpu-0";
    private const string MemberEndpoint = "http://gpu-0.ai.test:11434/";
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Bounds a hang only; no assertion depends on elapsed time.</summary>
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Non_positive_interval_disables_monitoring_without_timers_or_probes(int intervalSeconds)
    {
        var ct = TestContext.Current.CancellationToken;
        var registry = RegistryWithOneMember();
        var handler = new RecordingProbeHandler(signalAtSend: 1);
        var clock = new TimerRecordingTimeProvider(Now);
        using var monitor = CreateMonitor(registry, handler, clock, intervalSeconds);

        await monitor.StartAsync(ct);
        await monitor.ExecuteTask!.WaitAsync(HangGuard, ct);

        monitor.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue("a disabled monitor returns instead of looping");
        clock.DueTimes.Should().BeEmpty("a disabled monitor schedules neither the startup grace nor an interval wait");
        handler.Sends.Should().Be(0, "a disabled monitor never probes a member");

        registry.GetSource(SourceName)!.Members.Should().OnlyContain(member => member.HealthState == MemberHealthState.Unknown);
        var report = await new AiSourcesHealthContributor(registry).Check(ct);
        report.State.Should().Be(HealthState.Unknown, "an unmonitored source reads as not yet established, never as unhealthy");

        await monitor.StopAsync(ct);
    }

    [Fact]
    public async Task Positive_interval_probes_members_on_the_configured_interval()
    {
        const int intervalSeconds = 7;
        var ct = TestContext.Current.CancellationToken;
        var registry = RegistryWithOneMember();
        // The third send proves two full cycles completed, so the success threshold (2) has closed the circuit.
        var handler = new RecordingProbeHandler(signalAtSend: 3);
        var clock = new TimerRecordingTimeProvider(Now);
        using var monitor = CreateMonitor(registry, handler, clock, intervalSeconds);

        await monitor.StartAsync(ct);
        await handler.Reached.WaitAsync(HangGuard, ct);
        await monitor.StopAsync(ct);

        handler.Sends.Should().BeGreaterThanOrEqualTo(3);
        handler.Requests.Should().OnlyContain(request =>
            request.Method == HttpMethod.Head && request.Uri == new Uri(MemberEndpoint));

        var dueTimes = clock.DueTimes;
        dueTimes.Should().NotBeEmpty();
        dueTimes[0].Should().Be(AiSourceHealthMonitor.StartupGrace);
        dueTimes.Skip(1).Should().NotBeEmpty()
            .And.OnlyContain(due => due == TimeSpan.FromSeconds(intervalSeconds));

        registry.GetSource(SourceName)!.Members.Should().ContainSingle()
            .Which.HealthState.Should().Be(MemberHealthState.Healthy);
    }

    // ========================================================================
    // Helpers
    // ========================================================================

    private static AiSourceRegistry RegistryWithOneMember()
    {
        var registry = new AiSourceRegistry();
        registry.RegisterSource(new AiSourceDefinition
        {
            Name = SourceName,
            Provider = SourceName,
            Members =
            [
                new AiMemberDefinition { Name = MemberName, ConnectionString = MemberEndpoint }
            ]
        });
        return registry;
    }

    private static AiSourceHealthMonitor CreateMonitor(
        AiSourceRegistry registry,
        RecordingProbeHandler handler,
        TimeProvider clock,
        int intervalSeconds)
        => new(
            registry,
            new NoAdapterRegistry(),
            new RecordingHttpClientFactory(handler),
            Microsoft.Extensions.Options.Options.Create(new AiOptions { HealthProbeIntervalSeconds = intervalSeconds }),
            NullLogger<AiSourceHealthMonitor>.Instance,
            clock);

    /// <summary>No adapter claims the provider, so the monitor takes its HTTP reachability probe.</summary>
    private sealed class NoAdapterRegistry : IAiAdapterRegistry
    {
        public IReadOnlyList<IAiAdapter> All => [];

        public IAiAdapter? Get(string id) => null;
    }

    private sealed class RecordingHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    /// <summary>Answers every probe with 200 and records it; <see cref="Reached"/> completes at the given send.</summary>
    private sealed class RecordingProbeHandler(int signalAtSend) : HttpMessageHandler
    {
        private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<RecordedProbe> _requests = new();
        private int _sends;

        public int Sends => Volatile.Read(ref _sends);

        public IReadOnlyList<RecordedProbe> Requests => _requests.ToArray();

        public Task Reached => _reached.Task;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _requests.Enqueue(new RecordedProbe(request.Method, request.RequestUri));
            if (Interlocked.Increment(ref _sends) >= signalAtSend)
            {
                _reached.TrySetResult();
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request });
        }
    }

    private sealed record RecordedProbe(HttpMethod Method, Uri? Uri);
}
