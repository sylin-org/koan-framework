using System.Collections.Concurrent;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Routing;
using Koan.AI.Contracts.Sources;
using Koan.AI.Sources;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.AI.Health;

/// <summary>
/// Background service that monitors health of AI source members.
/// Updates <see cref="MemberHealthState"/> based on periodic connectivity probes
/// and implements a per-member circuit breaker pattern using <see cref="CircuitBreakerConfig"/>.
/// When <see cref="AiOptions.HealthProbeIntervalSeconds"/> is zero or negative the monitor is disabled: it returns
/// at once without waiting, creating a timer, or issuing a probe, so every member keeps the
/// <see cref="MemberHealthState.Unknown"/> state an un-probed member already reports (still routable, never Unhealthy).
/// </summary>
internal sealed class AiSourceHealthMonitor : BackgroundService
{
    private static readonly CircuitBreakerConfig DefaultCircuitBreaker = new();
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Wait before the first probe cycle so host startup can complete.</summary>
    internal static readonly TimeSpan StartupGrace = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<string, MemberCircuitState> _circuits = new(StringComparer.OrdinalIgnoreCase);
    private readonly IAiSourceRuntimeRegistry sourceRegistry;
    private readonly IAiAdapterRegistry adapterRegistry;
    private readonly IHttpClientFactory httpClientFactory;
    private readonly IOptions<AiOptions> options;
    private readonly ILogger<AiSourceHealthMonitor> logger;
    private readonly TimeProvider timeProvider;

    public AiSourceHealthMonitor(
        IAiSourceRuntimeRegistry sourceRegistry,
        IAiAdapterRegistry adapterRegistry,
        IHttpClientFactory httpClientFactory,
        IOptions<AiOptions> options,
        ILogger<AiSourceHealthMonitor> logger)
        : this(sourceRegistry, adapterRegistry, httpClientFactory, options, logger, TimeProvider.System)
    {
    }

    /// <summary>Creates a monitor whose waits and circuit-breaker clock run through <paramref name="timeProvider"/>.</summary>
    internal AiSourceHealthMonitor(
        IAiSourceRuntimeRegistry sourceRegistry,
        IAiAdapterRegistry adapterRegistry,
        IHttpClientFactory httpClientFactory,
        IOptions<AiOptions> options,
        ILogger<AiSourceHealthMonitor> logger,
        TimeProvider timeProvider)
    {
        this.sourceRegistry = sourceRegistry;
        this.adapterRegistry = adapterRegistry;
        this.httpClientFactory = httpClientFactory;
        this.options = options;
        this.logger = logger;
        this.timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var intervalSeconds = options.Value.HealthProbeIntervalSeconds;
        if (intervalSeconds <= 0)
        {
            // Disabled by contract (AiOptions.HealthProbeIntervalSeconds): no loop, no timer, no probes.
            // Members stay Unknown, which routing treats as usable and health reports as not yet established.
            logger.LogInformation(
                "AI health monitor disabled ({Option}={Interval}); source members stay Unknown",
                nameof(AiOptions.HealthProbeIntervalSeconds),
                intervalSeconds);
            return;
        }

        var interval = TimeSpan.FromSeconds(intervalSeconds);

        // Allow startup to complete before first probe cycle.
        await Task.Delay(StartupGrace, timeProvider, stoppingToken);

        logger.LogInformation("AI health monitor started (interval={Interval}s)", interval.TotalSeconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProbeAllMembers(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Unhandled error during AI health probe cycle");
            }

            await Task.Delay(interval, timeProvider, stoppingToken);
        }
    }

    private async Task ProbeAllMembers(CancellationToken ct)
    {
        var sources = sourceRegistry.GetRuntimeSources();
        if (sources.Count == 0) return;

        var activeCircuitKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var snapshot in sources)
        {
            var source = snapshot.Source;
            var cbConfig = source.CircuitBreaker ?? DefaultCircuitBreaker;

            foreach (var member in source.Members)
            {
                var circuitKey = CircuitKey(snapshot, member);
                activeCircuitKeys.Add(circuitKey);
                await ProbeMember(snapshot, member, cbConfig, circuitKey, ct);
            }
        }

        foreach (var stale in _circuits.Keys.Where(key => !activeCircuitKeys.Contains(key)))
            _circuits.TryRemove(stale, out _);
    }

    private async Task ProbeMember(
        AiSourceRuntimeSnapshot snapshot,
        AiMemberDefinition member,
        CircuitBreakerConfig cbConfig,
        string circuitKey,
        CancellationToken ct)
    {
        var circuit = _circuits.GetOrAdd(circuitKey, _ => new MemberCircuitState());
        var now = timeProvider.GetUtcNow();

        // If in break period, skip probe — stay Unhealthy.
        if (circuit.BreakUntilUtc is { } breakUntil && now < breakUntil)
        {
            return;
        }

        // If break period just expired, transition to Recovering (half-open).
        if (circuit.BreakUntilUtc is not null && now >= circuit.BreakUntilUtc)
        {
            TransitionState(snapshot, member, MemberHealthState.Recovering);
            circuit.BreakUntilUtc = null;
            circuit.ConsecutiveSuccesses = 0;
        }

        var success = await SendProbe(snapshot.Source.Provider, member.ConnectionString, ct);

        if (success)
        {
            circuit.ConsecutiveFailures = 0;
            circuit.ConsecutiveSuccesses++;

            if (circuit.ConsecutiveSuccesses >= cbConfig.SuccessThreshold
                && member.HealthState is not MemberHealthState.Healthy)
            {
                TransitionState(snapshot, member, MemberHealthState.Healthy);
            }
        }
        else
        {
            circuit.ConsecutiveSuccesses = 0;
            circuit.ConsecutiveFailures++;

            if (circuit.ConsecutiveFailures >= cbConfig.FailureThreshold
                && member.HealthState is not MemberHealthState.Unhealthy)
            {
                TransitionState(snapshot, member, MemberHealthState.Unhealthy);
                circuit.BreakUntilUtc = now.AddSeconds(cbConfig.BreakDurationSeconds);
                logger.LogWarning(
                    "AI member {Member} circuit opened — break until {BreakUntil}",
                    member.Name, circuit.BreakUntilUtc);
            }
        }

        circuit.LastProbeUtc = now;
    }

    private async Task<bool> SendProbe(string provider, string connectionString, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(ProbeTimeout);

            if (adapterRegistry.Get(provider) is IAiSourceInspector inspector)
            {
                var inspection = await inspector.InspectAsync(
                    new AiSourceCandidate { Provider = provider, Endpoint = connectionString },
                    cts.Token);
                return inspection.Available;
            }

            // Compatibility floor for third-party providers that predate endpoint inspection.
            var client = httpClientFactory.CreateClient("KoanAiHealthProbe");
            using var request = new HttpRequestMessage(HttpMethod.Head, connectionString);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);

            // Any HTTP response (even 4xx) means the endpoint is reachable.
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void TransitionState(
        AiSourceRuntimeSnapshot snapshot,
        AiMemberDefinition member,
        MemberHealthState newState)
    {
        var previous = member.HealthState;
        if (!sourceRegistry.TrySetMemberHealth(
                snapshot.Source.Name,
                snapshot.Revision,
                member.Name,
                newState))
        {
            return;
        }

        if (previous != newState)
        {
            logger.LogWarning(
                "AI member {Member} health: {Previous} -> {New}",
                member.Name, previous, newState);
        }
    }

    private static string CircuitKey(AiSourceRuntimeSnapshot snapshot, AiMemberDefinition member)
        => $"{snapshot.Source.Name}@{snapshot.Revision}::{member.Name}";

    /// <summary>
    /// Per-member circuit breaker tracking state.
    /// </summary>
    private sealed class MemberCircuitState
    {
        public int ConsecutiveFailures { get; set; }
        public int ConsecutiveSuccesses { get; set; }
        public DateTimeOffset? LastProbeUtc { get; set; }
        public DateTimeOffset? BreakUntilUtc { get; set; }
    }
}
