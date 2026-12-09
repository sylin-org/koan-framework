using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Core.Orchestration;
using Koan.Core.Routes;
using Koan.Core.Security;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Core;

/// <summary>
/// What an HTTP-routed data source declares once: its name in messages, its configuration section, its option
/// defaults, its HTTP profile and the path that answers when it is ready (ARCH-0151 §4).
/// </summary>
/// <param name="DisplayName">The product name used in messages, such as <c>Qdrant</c>.</param>
/// <param name="Section">The adapter's configuration section, such as <c>Koan:Data:Qdrant</c>. Its <c>Endpoint</c> and
/// <see cref="CredentialSetting"/> keys are named in corrections, and <c>{Section}:{CredentialSetting}</c> is the
/// credential's source.</param>
/// <param name="DefaultEndpoint">The endpoint the adapter's options hold, or <c>auto</c> or blank for discovery.</param>
/// <param name="DefaultApiKey">The credential the adapter's options hold, or null.</param>
/// <param name="Http">The adapter's HTTP profile.</param>
/// <param name="ReadyPath">The path a GET answers when the server can serve, such as <c>/readyz</c>.</param>
/// <param name="Names">The adapter's name grammar.</param>
public sealed record HttpSourceDeclaration(
    string DisplayName,
    string Section,
    string? DefaultEndpoint,
    string? DefaultApiKey,
    HttpProfile Http,
    string ReadyPath,
    NameGrammar Names)
{
    /// <summary>How long the source node's probe may take.</summary>
    public TimeSpan ProbeTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The setting a source's credential is read from, such as <c>ApiKey</c> or <c>Token</c>.</summary>
    public string CredentialSetting { get; init; } = "ApiKey";

    internal string Correction =>
        $"Verify {DisplayName} is running and reachable, and check {Section}:Endpoint and {CredentialSetting}.";

    internal CredentialResolver Credential(string? apiKey) =>
        CredentialResolver.Optional.FromOptions($"{Section}:{CredentialSetting}", apiKey);
}

/// <summary>
/// The part every HTTP-routed data factory shares, held once: the route of a source (a configured endpoint, <c>auto</c>,
/// or an explicit intent such as <c>zen-garden://weaviate</c> that the host's graph resolves at reach), its API key, the source node it declares with its probe, and the client a store sends through. A
/// factory keeps its identity, its profiles, its own limits and <c>CreateStore</c>, and calls this tool for the rest.
/// </summary>
public sealed class HttpSource
{
    /// <summary>The route that asks discovery for the endpoint.</summary>
    public const string Automatic = "auto";

    private readonly IAdapterFactory _owner;
    private readonly IConfiguration _configuration;
    private readonly DataSourceRegistry _sources;

    /// <summary>Creates the tool for <paramref name="owner"/>.</summary>
    /// <exception cref="InvalidOperationException">The default endpoint is neither <c>auto</c>, an explicit intent, nor an
    /// absolute HTTP or HTTPS URI.</exception>
    public HttpSource(IAdapterFactory owner, IConfiguration configuration, DataSourceRegistry sources, HttpSourceDeclaration declaration)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
        Declaration = declaration ?? throw new ArgumentNullException(nameof(declaration));
        if (!IsUnresolved(declaration.DefaultEndpoint))
            _ = NormalizeEndpoint(declaration.DefaultEndpoint, declaration.DisplayName);
    }

    /// <summary>The declaration this tool was built from.</summary>
    public HttpSourceDeclaration Declaration { get; }

    /// <summary>
    /// The source node for <paramref name="plan"/>: its route, the probe that reaches it, its credential and HTTP
    /// profile, and its provisioning consent. An endpoint that is not a URI declares a node that fails validation with
    /// the reason, until the configuration changes.
    /// </summary>
    public DataSourceNodeDescriptor Declare(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        var route = Resolve(plan.Source);
        if (route.Error is { } error)
        {
            return new DataSourceNodeDescriptor
            {
                Profile = new AdapterProfile { Names = Declaration.Names, Timeout = Declaration.ProbeTimeout },
                Lifecycle = new DataLifecycleSteps(
                    Validate: (_, _) => ValueTask.FromResult(DataTargetValidation.Invalid(
                        AdapterReason.Misconfigured,
                        error.Message,
                        $"Configure a valid {Declaration.DisplayName} http(s) endpoint, or set '{Automatic}'.",
                        untilChanged: true,
                        error: () => error)))
            };
        }

        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        return new DataSourceNodeDescriptor
        {
            Route = route.Endpoint?.ToString() ?? route.Intent ?? Automatic,
            DiscoveryService = _owner.Provider,
            Owner = new HttpSourceProbe(Declaration, _configuration, time, route.ApiKey),
            Profile = new AdapterProfile
            {
                Names = Declaration.Names,
                Timeout = Declaration.ProbeTimeout,
                Credential = Declaration.Credential(route.ApiKey),
                Http = Declaration.Http
            },
            ProvisionConsent = Consents(plan.Settings)
        };
    }

    /// <summary>
    /// The client a store sends through: the bound source node's own client when the graph built one; otherwise a client
    /// on the configured endpoint, or on the node's discovered route, with the node's credential before the option's.
    /// </summary>
    /// <exception cref="InvalidOperationException">The endpoint is not a URI, or no endpoint has resolved yet.</exception>
    public AdapterHttp Http(IDataStoreBinding? binding, string? source, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        if (binding?.SourceNode.Http is { } bound)
            return bound;

        var name = SourceName(source);
        var route = Resolve(name);
        if (route.Error is not null) throw route.Error;

        var endpoint = route.Endpoint;
        if (endpoint is null &&
            binding?.SourceNode.Route is { Length: > 0 } nodeRoute &&
            !IsUnresolved(nodeRoute))
        {
            endpoint = NormalizeEndpoint(nodeRoute, Declaration.DisplayName);
        }

        if (endpoint is null)
        {
            throw new InvalidOperationException(
                $"{Declaration.DisplayName} source '{name}' has not resolved an endpoint route yet.");
        }

        var secret = binding?.SourceNode.Credential;
        if (secret is null)
            Declaration.Credential(route.ApiKey).TryResolve(_configuration, out secret, out _);

        return AdapterHttp.Create(Declaration.Http, endpoint, secret, time);
    }

    /// <summary>Whether <paramref name="value"/> asks discovery for the endpoint: blank or <c>auto</c>.</summary>
    public static bool IsAuto(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        string.Equals(value.Trim(), Automatic, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether <paramref name="value"/> is a route the host's graph resolves at reach: <c>auto</c> (discovery) or an
    /// explicit intent such as <c>zen-garden://service</c>. A store reads the bound node's resolved route instead.
    /// </summary>
    public static bool IsUnresolved(string? value) => IsAuto(value) || ServiceIntent.Is(value);

    /// <summary>The endpoint as an absolute HTTP or HTTPS base address ending in a slash, without query or fragment.</summary>
    /// <exception cref="InvalidOperationException">The endpoint is not an absolute HTTP or HTTPS URI.</exception>
    public static Uri NormalizeEndpoint(string? endpoint, string displayName)
    {
        if (!Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(
                $"{displayName} endpoint '{endpoint}' must be an absolute HTTP or HTTPS URI.");
        }

        return new UriBuilder(uri)
        {
            Path = uri.AbsolutePath.TrimEnd('/') + "/",
            Query = string.Empty,
            Fragment = string.Empty
        }.Uri;
    }

    /// <summary>Whether a source's settings consent to provisioning in production.</summary>
    public static bool Consents(IReadOnlyDictionary<string, string> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Flag(settings, "AllowProductionProvisioning") || Flag(settings, "AllowProductionDdl");

        static bool Flag(IReadOnlyDictionary<string, string> settings, string key) =>
            settings.TryGetValue(key, out var raw) && bool.TryParse(raw, out var allowed) && allowed;
    }

    private Route Resolve(string? source)
    {
        var name = SourceName(source);
        var rawEndpoint = AdapterConnectionResolver.ResolveRoutedConnection(
            _configuration, _sources, _owner.Provider, name, Declaration.DefaultEndpoint, _owner);
        var apiKey = AdapterConnectionResolver.GetSourceSetting(
            _configuration, _sources, _owner.Provider, name, Declaration.CredentialSetting, Declaration.DefaultApiKey ?? string.Empty, _owner);
        var key = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey;

        if (IsAuto(rawEndpoint))
            return new Route(null, key, null);
        if (ServiceIntent.Is(rawEndpoint))
            return new Route(null, key, null, rawEndpoint!.Trim());

        try
        {
            return new Route(NormalizeEndpoint(rawEndpoint, Declaration.DisplayName), key, null);
        }
        catch (InvalidOperationException ex)
        {
            return new Route(null, key, ex);
        }
    }

    private static string SourceName(string? source) => string.IsNullOrWhiteSpace(source) ? "Default" : source;

    // Endpoint null and no error: the route is auto, or the explicit intent the graph resolves at reach.
    private readonly record struct Route(Uri? Endpoint, string? ApiKey, InvalidOperationException? Error, string? Intent = null);
}

/// <summary>
/// The probe of an HTTP-routed data source: a GET on its ready path without retry, answered by failure kind. It never
/// throws (ARCH-0151, the Probe mandate). Discovery and the source node use the same probe.
/// </summary>
public sealed class HttpSourceProbe : IAdapterProbe
{
    private readonly HttpSourceDeclaration _declaration;
    private readonly IConfiguration? _configuration;
    private readonly TimeProvider _time;
    private readonly string? _apiKey;

    /// <summary>Creates the probe.</summary>
    /// <param name="declaration">The source's declaration.</param>
    /// <param name="configuration">Where the credential is read.</param>
    /// <param name="time">The clock the probe's timeout runs on.</param>
    /// <param name="apiKey">The API key resolved for the source, or null.</param>
    public HttpSourceProbe(HttpSourceDeclaration declaration, IConfiguration? configuration, TimeProvider time, string? apiKey)
    {
        _declaration = declaration ?? throw new ArgumentNullException(nameof(declaration));
        _configuration = configuration;
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _apiKey = apiKey;
    }

    /// <inheritdoc />
    public async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        var name = _declaration.DisplayName;
        if (HttpSource.IsAuto(route))
        {
            return ProbeResult.Failed(
                AdapterReason.MissingDependency,
                $"{name} endpoint is set to '{HttpSource.Automatic}' and no backing instance was discovered.",
                _declaration.Correction);
        }

        if (ServiceIntent.Is(route))
        {
            return ProbeResult.Failed(
                AdapterReason.Misconfigured,
                $"{name} endpoint is the explicit intent '{Koan.Core.Redactor.DeIdentify(route)}', which the host's graph resolves before any probe.",
                "Reference and enable the discovery source the intent names, with a ready offering, or configure an http(s) endpoint.");
        }

        Uri endpoint;
        try
        {
            endpoint = HttpSource.NormalizeEndpoint(route, name);
        }
        catch (InvalidOperationException ex)
        {
            return ProbeResult.Failed(AdapterReason.Misconfigured, ex.Message, _declaration.Correction);
        }

        _declaration.Credential(_apiKey).TryResolve(_configuration, out var secret, out _);
        using var http = AdapterHttp.Create(_declaration.Http with { Retry = RetrySchedule.None }, endpoint, secret, _time);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _declaration.ReadyPath.TrimStart('/'));
            using var response = await http.Send(request, RetryScope.Never, neverCapture: true, ct: ct)
                .ConfigureAwait(false);
            return ProbeResult.Reached($"{name} answered {_declaration.ReadyPath}.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"{name} did not answer {_declaration.ReadyPath} before the probe timeout.",
                _declaration.Correction);
        }
        catch (AdapterFailureException ex)
        {
            var reason = ex.Kind switch
            {
                AdapterFailureKind.Unauthenticated or AdapterFailureKind.Forbidden => AdapterReason.Unauthenticated,
                AdapterFailureKind.InvalidRequest => AdapterReason.Misconfigured,
                _ => AdapterReason.Unreachable
            };
            return ProbeResult.Failed(
                reason,
                $"{name} health probe failed ({ex.NativeCode ?? ex.Kind.ToString()}).",
                _declaration.Correction);
        }
    }
}
