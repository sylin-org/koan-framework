using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Logging;
using Koan.Core.Nodes;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Routes;
using Koan.Core.Services;

namespace Koan.Core.Orchestration;

/// <summary>
/// Concern-owned discovery template used by every production service adapter (ARCH-0151, core layer 5.4).
/// Adapters describe protocol-specific inputs and normalization, and answer <see cref="Probe"/>; the template owns
/// precedence, the probe's time bound, which answers it accepts, and the correction when nothing is found.
/// </summary>
/// <remarks>
/// <c>auto</c> means discover: the candidates (environment, activated contributors, Aspire, the service's well-known
/// container and local addresses) are each probed, and a failure names what was tried and how to correct it. It never
/// yields an address nothing answered at. A candidate is accepted when its probe is reachable, or unauthenticated (a
/// server answered and refused the credential, so it is there); the result reports the probe with the route. Every
/// candidate is probed at once: discovery takes the best-priority one that is accepted as soon as every candidate before it
/// has failed, and cancels the rest, so it waits about as long as its slowest deciding candidate, not their sum.
/// </remarks>
public abstract class ServiceDiscoveryAdapterBase : IServiceDiscoveryAdapter, IAdapterProbe, IDisposable
{
    private const string AutomaticConfigurationValue = "auto";

    // The ceiling of one probe call; the time the caller gives (DiscoveryContext.HealthCheckTimeout) is shorter.
    private static readonly HttpProfile ProbeProfile = new() { Timeout = TimeSpan.FromSeconds(30), Retry = RetrySchedule.None };

    protected readonly IConfiguration _configuration;
    protected readonly ILogger _logger;
    private AdapterHttp? _probeHttp;

    protected ServiceDiscoveryAdapterBase(IConfiguration configuration, ILogger logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    public abstract string ServiceName { get; }
    public virtual string[] Aliases => [];
    public virtual int Priority => 10;

    public async Task<AdapterDiscoveryResult> Discover(
        DiscoveryContext context,
        CancellationToken cancellationToken = default)
    {
        KoanLog.ConfigDebug(_logger, LogActions.Start, null, ("service", ServiceName));

        // Get our own KoanServiceAttribute
        var attribute = GetServiceAttribute();
        if (attribute == null)
        {
            return AdapterDiscoveryResult.Failed(ServiceName, "No KoanServiceAttribute found on adapter factory");
        }

        // Build discovery candidates based on orchestration mode
        var candidates = BuildDiscoveryCandidates(attribute, context);

        // Probe every candidate at once; decide in priority order, so a better candidate still wins over a faster one.
        var ordered = candidates.OrderBy(c => c.Priority).ToArray();
        using var rest = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var probes = ordered.Select(candidate =>
        {
            KoanLog.ConfigDebug(_logger, LogActions.Try, null,
                ("service", ServiceName),
                ("method", candidate.Method),
                ("url", Redactor.DeIdentify(candidate.Url)));
            return ValidateCandidate(candidate.Url, context, rest.Token);
        }).ToArray();

        var tried = new List<string>();
        try
        {
            for (var i = 0; i < ordered.Length; i++)
            {
                var candidate = ordered[i];
                var (accepted, probe) = await probes[i];
                if (accepted)
                {
                    KoanLog.ConfigInfo(_logger, LogActions.Decide, LogOutcomes.Success,
                        ("service", ServiceName),
                        ("method", candidate.Method),
                        ("url", Redactor.DeIdentify(candidate.Url)),
                        ("reason", probe?.Reason?.ToString() ?? "reachable"));

                    return AdapterDiscoveryResult.Success(ServiceName, candidate.Url, candidate.Method, probe);
                }

                tried.Add($"{candidate.Method} {Redactor.DeIdentify(candidate.Url)} ({probe})");
            }
        }
        finally
        {
            // The candidates no longer deciding are cancelled, and discovery returns only once they have stopped.
            await rest.CancelAsync();
            foreach (var each in probes)
            {
                try { await each; }
                catch (OperationCanceledException) when (rest.IsCancellationRequested) { }
            }
        }

        KoanLog.ConfigWarning(_logger, LogActions.Decide, LogOutcomes.Failed,
            ("service", ServiceName));
        return AdapterDiscoveryResult.Failed(
            ServiceName,
            tried.Count == 0
                ? $"No {ServiceName} candidate address was available to probe."
                : $"No {ServiceName} answered at the {tried.Count} candidate(s) tried: {string.Join("; ", tried)}.",
            $"Start {ServiceName} at its well-known local address, or configure its endpoint explicitly.");
    }

    /// <summary>Override to specify which factory type contains KoanServiceAttribute</summary>
    protected abstract Type GetFactoryType();

    /// <summary>
    /// Asks <paramref name="route"/> whether the service is there. Never throws: a failure is an answer with a reason
    /// (<see cref="Unanswered"/> classifies a caught exception). <paramref name="ct"/> is cancelled when the time the
    /// caller gave is up.
    /// </summary>
    public abstract ValueTask<ProbeResult> Probe(string route, CancellationToken ct);

    /// <summary>
    /// A selection this adapter applies after an accepted probe, with the caller's parameters (such as a required
    /// model). The default admits every candidate.
    /// </summary>
    protected virtual ValueTask<bool> Admits(string route, DiscoveryContext context, CancellationToken ct)
        => ValueTask.FromResult(true);

    /// <summary>
    /// The probe's HTTP client for <paramref name="route"/>: no retry, no credential, bounded by the probe's token. One
    /// connection pool serves every probe of this adapter.
    /// </summary>
    protected AdapterHttp ProbeHttp(Uri route)
    {
        var http = Volatile.Read(ref _probeHttp);
        if (http is null)
        {
            var created = AdapterHttp.Create(ProbeProfile, route, credential: null, TimeProvider.System);
            http = Interlocked.CompareExchange(ref _probeHttp, created, null) ?? created;
            if (!ReferenceEquals(http, created)) created.Dispose();
        }

        return http.At(route);
    }

    /// <summary>The answer a caught failure stands for, with this service's correction.</summary>
    protected ProbeResult Unanswered(Exception error)
        => ProbeResult.From(error, $"Start {ServiceName} at this address, or configure a reachable {ServiceName} endpoint.");

    /// <summary>Disposes the probe's HTTP client.</summary>
    public void Dispose() => Interlocked.Exchange(ref _probeHttp, null)?.Dispose();

    /// <summary>
    /// Template method for building discovery candidates with service-specific customization.
    /// ARCH-0068: Moved container/local/Aspire orchestration logic into base class to eliminate
    /// 60-70 lines of duplication from each of 12 discovery adapters.
    /// </summary>
    protected IEnumerable<DiscoveryCandidate> BuildDiscoveryCandidates(KoanServiceAttribute attribute, DiscoveryContext context)
    {
        var candidates = new List<DiscoveryCandidate>();

        // A required source is a hard promise. Its candidates still receive adapter-owned normalization and
        // health qualification, but no autonomous, environment, Aspire, or explicit-config candidate may enter.
        if (context.PlannedCandidateMode == DiscoveryCandidateMode.Required)
        {
            AddPlannedCandidates(candidates, context);
            ApplyCandidateParameters(candidates, context);
            return candidates.Where(static candidate => !string.IsNullOrWhiteSpace(candidate.Url));
        }

        // 1. Add service-specific environment-variable candidates. These preserve legacy/raw environment
        // conventions that are not already represented by IConfiguration, but never override concrete app intent.
        candidates.AddRange(GetEnvironmentCandidates()
            .Where(static candidate => candidate is not null && !string.IsNullOrWhiteSpace(candidate.Url))
            .Select(static candidate => candidate with { Priority = DiscoveryCandidatePriority.Environment }));

        // 2. Fold the host plan's live automatic candidates into the shared health-checked election.
        AddPlannedCandidates(candidates, context);

        // 3. Add concrete explicit configuration candidates. The literal "auto" is a declaration that the
        // shared pipeline should decide; it is not itself a usable endpoint.
        var explicitConfig = ReadExplicitConfiguration();
        if (IsConcreteExplicitConfiguration(explicitConfig))
        {
            candidates.Add(new DiscoveryCandidate(
                explicitConfig!,
                "explicit-config",
                DiscoveryCandidatePriority.ExplicitConfiguration));
        }

        // 4. Adapter-specific runtime topology. Adapters may describe their topology here, but cannot replace
        // the shared environment/config/contributor/Aspire pipeline around it.
        candidates.AddRange(AdmitLocal(BuildRuntimeCandidates(attribute), context)
            .Where(static candidate => candidate is not null && !string.IsNullOrWhiteSpace(candidate.Url))
            .Select(static candidate => candidate.Priority < DiscoveryCandidatePriority.Automatic
                ? candidate with { Priority = DiscoveryCandidatePriority.Automatic }
                : candidate));

        // 5. Aspire is an automatic discovery source. Insert first so the stable priority sort tries it ahead
        // of contributed and topology guesses, while concrete explicit configuration remains authoritative.
        if (context.OrchestrationMode == OrchestrationMode.AspireAppHost)
        {
            var aspireUrl = ReadAspireServiceDiscovery();
            if (!string.IsNullOrWhiteSpace(aspireUrl))
            {
                candidates.Insert(0, new DiscoveryCandidate(
                    aspireUrl,
                    "aspire-discovery",
                    DiscoveryCandidatePriority.Automatic));
                KoanLog.ConfigDebug(_logger, "discovery.candidate", null,
                    ("service", ServiceName),
                    ("method", "aspire-discovery"),
                    ("url", Redactor.DeIdentify(aspireUrl)));
            }
        }

        // 6. Apply service-specific connection parameters and normalization
        // Always call ApplyConnectionParameters to allow adapters to normalize URLs even without parameters
        ApplyCandidateParameters(candidates, context);

        return candidates.Where(c => !string.IsNullOrWhiteSpace(c.Url));
    }

    /// <summary>
    /// Adopting whatever answers on this machine's loopback or the Docker host gateway is a development
    /// convenience: in Production it would bind the service's credential to an arbitrary local listener. It is a
    /// <see cref="KoanMagic"/> (ARCH-0128): silent in Development, announced elsewhere, refused in Production without
    /// <c>Koan:Discovery:AllowLocalInProduction</c> or <c>Koan:AllowMagicInProduction</c>. Compose service names,
    /// environment, Aspire and explicit candidates are not local and are untouched.
    /// </summary>
    private IEnumerable<DiscoveryCandidate> AdmitLocal(IEnumerable<DiscoveryCandidate> runtime, DiscoveryContext context)
    {
        var all = runtime.Where(static candidate => candidate is not null).ToList();
        if (!all.Any(static candidate => IsLocalAddress(candidate.Url))) return all;

        var configuration = context.Configuration;
        var magic = new KoanMagic(
            Capability: $"automatic loopback/host-gateway discovery for {ServiceName}",
            Risk: "Koan would adopt whatever answers on localhost or host.docker.internal and attach the service's "
                + "credentials to it, which in production is a listener nobody named.",
            Remedy: $"configure {ServiceName}'s endpoint explicitly, or set {Infrastructure.Constants.Configuration.Discovery.AllowLocalInProduction}=true",
            Consent: configuration is not null && Koan.Core.Configuration.Read(configuration,
                Infrastructure.Constants.Configuration.Discovery.AllowLocalInProduction, false));
        var allowMagic = configuration is null
            ? (bool?)null
            : Koan.Core.Configuration.Read(configuration, Infrastructure.Constants.Configuration.Koan.AllowMagicInProduction, false);

        return KoanEnv.Gate.Announce(magic, _logger, context.Environment, allowMagic)
            ? all
            : all.Where(static candidate => !IsLocalAddress(candidate.Url)).ToList();
    }

    private static bool IsLocalAddress(string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri)
           && (uri.IsLoopback
               || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
               || string.Equals(uri.Host, "host.docker.internal", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Describe service-specific runtime topology candidates. The shared pipeline retains ownership of
    /// environment, explicit configuration, activated contributors, Aspire precedence, normalization, and health.
    /// </summary>
    protected virtual IEnumerable<DiscoveryCandidate> BuildRuntimeCandidates(KoanServiceAttribute attribute)
    {
        var candidates = new List<DiscoveryCandidate>();

        if (KoanEnv.InContainer)
        {
            // In container: Try container instance first, then local fallback
            if (!string.IsNullOrWhiteSpace(attribute.Host))
            {
                var containerUrl = $"{attribute.Scheme}://{attribute.Host}:{attribute.EndpointPort}";
                candidates.Add(new DiscoveryCandidate(
                    containerUrl,
                    "container-instance",
                    DiscoveryCandidatePriority.Automatic));
                KoanLog.ConfigDebug(_logger, "discovery.candidate", null,
                    ("service", ServiceName),
                    ("method", "container-instance"),
                    ("url", Redactor.DeIdentify(containerUrl)));
            }

            // Reach a service on the Docker HOST from inside a container. `host.docker.internal` is the
            // Docker-provided host gateway (Docker Desktop / WSL2 by default; Linux needs
            // --add-host=host.docker.internal:host-gateway). Tried AFTER the compose service and BEFORE localhost
            // (which, inside a container, is the container itself). An unresolvable host simply fails the health
            // probe and the next candidate is tried.
            if (!string.IsNullOrWhiteSpace(attribute.LocalHost))
            {
                var dockerHostUrl = $"{attribute.LocalScheme}://host.docker.internal:{attribute.LocalPort}";
                candidates.Add(new DiscoveryCandidate(
                    dockerHostUrl,
                    "docker-host",
                    DiscoveryCandidatePriority.HostGateway));
                KoanLog.ConfigDebug(_logger, "discovery.candidate", null,
                    ("service", ServiceName),
                    ("method", "docker-host"),
                    ("url", Redactor.DeIdentify(dockerHostUrl)));
            }

            // Local fallback when in container
            if (!string.IsNullOrWhiteSpace(attribute.LocalHost))
            {
                var localhostUrl = $"{attribute.LocalScheme}://{attribute.LocalHost}:{attribute.LocalPort}";
                candidates.Add(new DiscoveryCandidate(
                    localhostUrl,
                    "local-fallback",
                    DiscoveryCandidatePriority.LoopbackFallback));
                KoanLog.ConfigDebug(_logger, "discovery.candidate", null,
                    ("service", ServiceName),
                    ("method", "local-fallback"),
                    ("url", Redactor.DeIdentify(localhostUrl)));
            }
        }
        else
        {
            // Standalone (not in container): Local only
            if (!string.IsNullOrWhiteSpace(attribute.LocalHost))
            {
                var localhostUrl = $"{attribute.LocalScheme}://{attribute.LocalHost}:{attribute.LocalPort}";
                candidates.Add(new DiscoveryCandidate(
                    localhostUrl,
                    "local",
                    DiscoveryCandidatePriority.Automatic));
                KoanLog.ConfigDebug(_logger, "discovery.candidate", null,
                    ("service", ServiceName),
                    ("method", "local"),
                    ("url", Redactor.DeIdentify(localhostUrl)));
            }
        }

        return candidates;
    }

    /// <summary>
    /// Override to provide service-specific environment variable candidates.
    /// Example: Check MONGO_URLS, POSTGRES_URLS, REDIS_URLS environment variables.
    /// </summary>
    protected virtual IEnumerable<DiscoveryCandidate> GetEnvironmentCandidates()
    {
        return Enumerable.Empty<DiscoveryCandidate>();
    }

    /// <summary>
    /// Override to apply service-specific connection parameters to discovered URLs.
    /// Example: Add database name, credentials, or connection options to base URL.
    /// </summary>
    /// <param name="baseUrl">The discovered base URL</param>
    /// <param name="parameters">Service-specific parameters from context</param>
    /// <returns>Enhanced URL with parameters applied, or original URL if no changes needed</returns>
    protected virtual string ApplyConnectionParameters(string baseUrl, IDictionary<string, object> parameters)
    {
        return baseUrl; // Default: no parameter application
    }

    /// <summary>
    /// Report a provider normalization failure through the shared safe discovery boundary.
    /// Use only when the provider deliberately retains the original candidate as a fallback.
    /// </summary>
    protected void ReportNormalizationFailure(string candidate, Exception exception)
        => KoanLog.ConfigDebug(_logger, LogActions.Normalize, LogOutcomes.Failure,
            ("service", ServiceName),
            ("url", candidate),
            ("error", exception));

    private KoanServiceAttribute? GetServiceAttribute() =>
        GetFactoryType().GetCustomAttribute<KoanServiceAttribute>();

    private static bool IsConcreteExplicitConfiguration(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && !string.Equals(value.Trim(), AutomaticConfigurationValue, StringComparison.OrdinalIgnoreCase);

    // Probes the candidate within the caller's time, then applies the adapter's own selection. Only the caller's own
    // cancellation throws.
    private async Task<(bool Accepted, ProbeResult? Probe)> ValidateCandidate(
        string serviceUrl,
        DiscoveryContext context,
        CancellationToken cancellationToken)
    {
        if (!context.RequireHealthValidation) return (true, null);

        var probe = await ProbeResult.Within(this, serviceUrl, context.HealthCheckTimeout, context.Time, cancellationToken);
        if (probe.Reason is not (null or AdapterReason.Unauthenticated))
        {
            KoanLog.ConfigDebug(_logger, LogActions.Health, LogOutcomes.Failure,
                ("service", ServiceName),
                ("url", Redactor.DeIdentify(serviceUrl)),
                ("reason", probe.Reason.ToString()),
                ("error", probe.Message));
            return (false, probe);
        }

        try
        {
            using var deadline = new CancellationTokenSource(context.HealthCheckTimeout, context.Time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
            if (await Admits(serviceUrl, context, linked.Token)) return (true, probe);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            KoanLog.ConfigDebug(_logger, LogActions.Health, LogOutcomes.Failure,
                ("service", ServiceName),
                ("url", Redactor.DeIdentify(serviceUrl)),
                ("error", Redactor.DeIdentify(ex.Message)));
        }

        return (false, ProbeResult.Failed(AdapterReason.MissingDependency,
            $"{ServiceName} answered, but this adapter's selection did not admit it.",
            $"Make what {ServiceName}'s caller requires available at this address, or configure another endpoint."));
    }

    /// <summary>Override to customize configuration reading</summary>
    protected virtual string? ReadExplicitConfiguration() => null;

    /// <summary>Override to implement Aspire service discovery</summary>
    protected virtual string? ReadAspireServiceDiscovery() => null;

    private void AddPlannedCandidates(List<DiscoveryCandidate> candidates, DiscoveryContext context)
    {
        if (context.PlannedCandidates is not { Count: > 0 }) return;

        foreach (var candidate in context.PlannedCandidates)
        {
            if (candidate is null || string.IsNullOrWhiteSpace(candidate.Url)) continue;
            var normalized = candidate with { Priority = DiscoveryCandidatePriority.Automatic };
            candidates.Add(normalized);
            KoanLog.ConfigDebug(_logger, "discovery.candidate", null,
                ("service", ServiceName),
                ("method", normalized.Method),
                ("url", Redactor.DeIdentify(normalized.Url)));
        }
    }

    private void ApplyCandidateParameters(List<DiscoveryCandidate> candidates, DiscoveryContext context)
    {
        var parameters = context.Parameters ?? new Dictionary<string, object>();
        for (var index = 0; index < candidates.Count; index++)
        {
            if (string.IsNullOrWhiteSpace(candidates[index].Url)) continue;
            var enhancedUrl = ApplyConnectionParameters(candidates[index].Url, parameters);
            if (enhancedUrl != candidates[index].Url)
            {
                candidates[index] = candidates[index] with { Url = enhancedUrl };
            }
        }
    }

    private static class LogActions
    {
        public const string Start = "discovery.start";
        public const string Try = "discovery.try";
        public const string Decide = "discovery.decide";
        public const string Health = "discovery.health";
        public const string Normalize = "discovery.normalize";
    }

    private static class LogOutcomes
    {
        public const string Success = "success";
        public const string Failed = "failed";
        public const string Failure = "failure";
    }
}
