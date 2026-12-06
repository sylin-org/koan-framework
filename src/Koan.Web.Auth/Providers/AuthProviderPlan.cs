using Koan.Core.Composition;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Core.Providers;
using Koan.Core.Security;
using Koan.Web.Auth.Hosting;
using Koan.Web.Auth.Infrastructure;
using Koan.Web.Auth.Options;
using Microsoft.Extensions.Options;

namespace Koan.Web.Auth.Providers;

/// <summary>
/// One host's authentication providers, compiled once: each provider's effective options, whether configuration lets it
/// serve, and the default election. Each provider is a node in the host's graph (<c>auth:{id}</c>, family
/// <c>auth</c>, not required): its credential is the client secret, and one Validate-tier step (<see cref="ProviderScheme"/>)
/// gives the node its verdict: what configuration refuses (disabled, not configured, incomplete), or the provider's
/// scheme registered. Nothing here throws for one provider's configuration; the provider's node says what to change.
/// </summary>
internal sealed class AuthProviderPlan : IAuthProviderCatalog
{
    /// <summary>The family of a provider's node.</summary>
    public const string Family = "auth";

    private readonly IReadOnlyDictionary<string, AuthProviderRoute> _routes;

    public AuthProviderPlan(
        IOptions<AuthOptions> options,
        IEnumerable<AuthProviderDefinition> definitions,
        IEnumerable<IAuthProtocol> protocols,
        AdapterGraph graph,
        IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(services);

        var configured = options.Value;
        var protocolCatalog = ProviderCatalog<IAuthProtocol>.Compile(
            protocols ?? [],
            static protocol => new ProviderCandidateDescriptor(protocol.Protocol));
        foreach (var protocol in protocolCatalog.Candidates)
        {
            if (string.Equals(protocol.Id, AuthProviderProtocols.Oidc, StringComparison.OrdinalIgnoreCase)
                || string.Equals(protocol.Id, AuthProviderProtocols.OAuth2, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Authentication protocol '{protocol.Id}' is owned by Koan Web Auth and cannot be replaced by a connector.");
            }
        }

        var catalog = ProviderCatalog<AuthProviderDefinition>.Compile(
            definitions,
            static definition => new ProviderCandidateDescriptor(
                definition.Id,
                priority: definition.Defaults.Priority ?? 0));

        var compiled = new List<(string Id, ProviderOptions Effective, AuthProviderDefinition Definition, bool Explicit)>();
        foreach (var candidate in catalog.Candidates)
        {
            var definition = candidate.Value;
            var isExplicit = configured.Providers.TryGetValue(candidate.Id, out var overlay);
            compiled.Add((candidate.Id, isExplicit ? ProviderOptions.Merge(definition.Defaults, overlay!) : definition.Defaults,
                definition, isExplicit));
        }

        // Web Auth itself owns generic OIDC/OAuth2 mechanics. An explicitly configured provider therefore needs no
        // behaviorless "generic OIDC connector" package; config-only ids become exact candidates here.
        foreach (var (id, provider) in configured.Providers.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            if (compiled.Any(entry => string.Equals(entry.Id, id, StringComparison.OrdinalIgnoreCase))) continue;
            compiled.Add((id, provider, new AuthProviderDefinition(id, provider, Automatic: false, Available: true,
                AvailabilityReason: "configuration-defined"), true));
        }

        var routes = new Dictionary<string, AuthProviderRoute>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, effective, definition, isExplicit) in compiled)
            routes.Add(id, Compile(id, effective, definition, isExplicit, protocolCatalog, graph, services));

        _routes = routes;
        Routes = routes.Values.OrderBy(static route => route.Info.Id, StringComparer.Ordinal).ToArray();
        Providers = Routes.Select(static route => route.Info).ToArray();

        DefaultRoute = ElectDefault(configured, Routes);
        Default = DefaultRoute?.Info;
        Receipt = DefaultRoute is null
            ? null
            : new ProviderSelectionReceipt(
                "auth:provider:default",
                DefaultRoute.Info.Id,
                DefaultRoute.Info.Explicit ? ProviderIntentPosture.Required : ProviderIntentPosture.Automatic,
                DefaultRoute.Info.Priority,
                DefaultRoute.ElectionReason);
    }

    internal IReadOnlyList<AuthProviderRoute> Routes { get; }
    internal AuthProviderRoute? DefaultRoute { get; }
    internal ProviderSelectionReceipt? Receipt { get; }

    public IReadOnlyList<AuthProviderInfo> Providers { get; }
    public AuthProviderInfo? Default { get; }

    public AuthProviderInfo? Find(string? id)
        => FindRoute(id)?.Info;

    /// <summary>The node id of provider <paramref name="providerId"/>.</summary>
    public static string NodeId(string providerId) => $"{Family}:{providerId}";

    internal AuthProviderRoute? FindRoute(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return _routes.TryGetValue(id.Trim(), out var route) ? route : null;
    }

    private static AuthProviderRoute Compile(
        string id,
        ProviderOptions effective,
        AuthProviderDefinition definition,
        bool isExplicit,
        ProviderCatalog<IAuthProtocol> protocols,
        AdapterGraph graph,
        IServiceProvider services)
    {
        var protocol = NormalizeProtocol(effective.Type);
        var displayName = string.IsNullOrWhiteSpace(effective.DisplayName) ? id : effective.DisplayName.Trim();
        var priority = effective.Priority ?? definition.Defaults.Priority ?? 0;
        var scopes = effective.Scopes ?? [];
        var customProtocol = protocols.Find(protocol);
        var challenge = protocol is AuthProviderProtocols.Oidc or AuthProviderProtocols.OAuth2 || customProtocol is not null
            ? $"/auth/{id}/challenge"
            : null;
        var section = $"Koan:Web:Auth:Providers:{id}";
        var refusal = Refusal(id, section, effective, definition, isExplicit, protocol, customProtocol, protocols);

        var http = definition.Http ?? ProviderHttp.Default;
        var route = new AuthProviderRoute(id, effective, isExplicit ? "explicit-configuration" : "automatic-local-provider", refusal)
        {
            Http = http,
            SelfHosted = refusal is null && ProviderHttp.SelfHosted(protocol, effective)
        };
        // The back-channel is the node's bound client: declared only for a provider the layer seeds and may serve at a
        // network address, so a refused provider's verdict is its refusal and a self-hosted one has no route (its
        // back-channel reads the bound address at use).
        var backchannel = refusal is null ? ProviderHttp.Route(protocol, effective) : null;
        var node = graph.Declare(new NodeDeclaration(NodeId(id), Family)
        {
            Route = backchannel,
            Dependencies = refusal is null && definition.Dependencies is { Count: > 0 } dependencies ? dependencies : [],
            Profile = new AdapterProfile
            {
                Credential = CredentialResolver.Optional.FromOptions($"{section}:{nameof(ProviderOptions.ClientSecret)}", effective.ClientSecret),
                Http = backchannel is null ? null : http
            },
            Steps = [new ProviderScheme(route, services, customProtocol as IAuthProtocolReadiness)]
        });
        route.Info = new AuthProviderInfo(id, displayName, protocol, refusal is null, isExplicit, definition.Automatic, priority,
            effective.Icon, scopes, challenge, node);
        return route;
    }

    // What configuration refuses, as the verdict the provider's node takes; null when the provider may serve.
    private static StepVerdict? Refusal(
        string id,
        string section,
        ProviderOptions effective,
        AuthProviderDefinition definition,
        bool isExplicit,
        string protocol,
        IAuthProtocol? customProtocol,
        ProviderCatalog<IAuthProtocol> protocols)
    {
        if (!definition.Available)
        {
            return StepVerdict.CouldNot(AdapterReason.NotInstalled,
                $"Provider '{id}' is not available: {definition.AvailabilityReason ?? "its connector is unavailable"}.",
                $"Enable the connector capability for provider '{id}' or remove its configuration.",
                untilChanged: true);
        }

        if (!effective.Enabled)
        {
            return StepVerdict.CouldNot(AdapterReason.Disabled,
                $"Provider '{id}' is disabled by configuration.",
                $"Set {section}:Enabled=true to use it.",
                untilChanged: true);
        }

        if (!isExplicit && !definition.Automatic)
        {
            return StepVerdict.CouldNot(AdapterReason.NotConfigured,
                $"Provider '{id}' is not configured.",
                $"Configure {section} with the provider credentials to activate it.",
                untilChanged: true);
        }

        var corrections = customProtocol is not null
            ? customProtocol.Validate(id, effective) ?? [$"Authentication protocol '{protocol}' returned no validation result."]
            : MissingFields(protocol, effective, protocols.Candidates.Select(static candidate => candidate.Id))
                .Select(field => $"{section}:{field} is missing.").ToArray();
        if (corrections.Count == 0) return null;

        return StepVerdict.CouldNot(AdapterReason.Misconfigured,
            $"Provider '{id}' is {(isExplicit ? "configured" : "automatic")} but its '{protocol}' configuration is incomplete or unsupported.",
            string.Join(" ", corrections) + $" Correct {section}, or disable or remove the provider.",
            untilChanged: true);
    }

    private static AuthProviderRoute? ElectDefault(AuthOptions options, IReadOnlyList<AuthProviderRoute> routes)
    {
        if (!string.IsNullOrWhiteSpace(options.PreferredProviderId))
        {
            var preferred = routes.FirstOrDefault(route =>
                string.Equals(route.Info.Id, options.PreferredProviderId, StringComparison.OrdinalIgnoreCase));
            if (preferred is null)
            {
                throw new InvalidOperationException(
                    $"Koan Web Auth PreferredProviderId '{options.PreferredProviderId}' is unknown. " +
                    $"Available providers: {FormatIds(routes)}.");
            }

            if (!preferred.Info.Eligible)
            {
                throw new InvalidOperationException(
                    $"Koan Web Auth PreferredProviderId '{preferred.Info.Id}' is not eligible ({preferred.Refusal!.Message}). " +
                    preferred.Refusal.Correction);
            }

            return preferred.Elected("preferred-provider");
        }

        return routes
            .Where(static route => route.Info.Eligible)
            .OrderByDescending(static route => route.Info.Explicit)
            .ThenByDescending(static route => route.Info.Priority)
            .ThenBy(static route => route.Info.Id, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    private static List<string> MissingFields(string protocol, ProviderOptions options, IEnumerable<string> customProtocols)
    {
        var missing = new List<string>();
        if (protocol == AuthProviderProtocols.Oidc)
        {
            Require(options.Authority, nameof(ProviderOptions.Authority));
            Require(options.ClientId, nameof(ProviderOptions.ClientId));
            Require(options.ClientSecret, nameof(ProviderOptions.ClientSecret));
        }
        else if (protocol == AuthProviderProtocols.OAuth2)
        {
            Require(options.AuthorizationEndpoint, nameof(ProviderOptions.AuthorizationEndpoint));
            Require(options.TokenEndpoint, nameof(ProviderOptions.TokenEndpoint));
            Require(options.UserInfoEndpoint, nameof(ProviderOptions.UserInfoEndpoint));
            Require(options.ClientId, nameof(ProviderOptions.ClientId));
            Require(options.ClientSecret, nameof(ProviderOptions.ClientSecret));
        }
        else
        {
            var supported = new[] { AuthProviderProtocols.Oidc, AuthProviderProtocols.OAuth2 }
                .Concat(customProtocols).Order(StringComparer.Ordinal);
            missing.Add($"Type (supported: {string.Join(", ", supported)}; reference the connector for another protocol)");
        }

        return missing;

        void Require(string? value, string field)
        {
            if (string.IsNullOrWhiteSpace(value)) missing.Add(field);
        }
    }

    private static string NormalizeProtocol(string? protocol)
        => string.IsNullOrWhiteSpace(protocol)
            ? AuthProviderProtocols.Oidc
            : protocol.Trim().ToLowerInvariant();

    private static string FormatIds(IEnumerable<AuthProviderRoute> routes)
    {
        var ids = routes.Select(static route => route.Info.Id).Order(StringComparer.Ordinal).ToArray();
        return ids.Length == 0 ? "none" : string.Join(", ", ids);
    }
}

/// <summary>
/// One provider as the plan compiled it: its effective options, why it was elected if it is, what configuration
/// refuses (null when it may serve), the HTTP its back-channel speaks, and whether this application serves it.
/// </summary>
internal sealed class AuthProviderRoute(string id, ProviderOptions options, string electionReason, StepVerdict? refusal)
{
    public string Id { get; } = id;
    public ProviderOptions Options { get; } = options;
    public string ElectionReason { get; private init; } = electionReason;
    public StepVerdict? Refusal { get; } = refusal;
    public AuthProviderInfo Info { get; set; } = null!;

    /// <summary>The HTTP the provider's back-channel speaks (<see cref="ProviderHttp"/>).</summary>
    public HttpProfile Http { get; init; } = ProviderHttp.Default;

    /// <summary>True when this application serves the provider (relative endpoints): its node has no route.</summary>
    public bool SelfHosted { get; init; }

    public AuthProviderRoute Elected(string reason) => new(Id, Options, reason, Refusal) { Info = Info, Http = Http, SelfHosted = SelfHosted };
}
