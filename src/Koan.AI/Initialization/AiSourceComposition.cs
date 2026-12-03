using Koan.AI.Catalog;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Sources;
using Koan.AI.Limits;
using Koan.AI.Testing;
using Koan.Core;
using Koan.Core.Diagnostics;
using Koan.Core.Failures;
using Koan.Core.Logging;
using Koan.Core.Nodes;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Routes;
using Koan.Core.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Koan.AI.Initialization;

/// <summary>
/// The AI layer's one compose step (Ai§7, T10). Every registered adapter becomes a source: its profile is gated, a
/// local check that makes no model call says whether it is usable, election chooses one source per verb, and each
/// source's node is declared with its <see cref="AiSourceSlot"/>, required when elected. The source definition routing
/// reads is derived from the profile and the binding; no adapter writes activation code.
/// </summary>
internal sealed class AiSourceComposition
{
    /// <summary>The verbs, with the interface that carries each and the capability name routing pins it by.</summary>
    internal static readonly IReadOnlyList<(AiVerb Verb, Type Interface, string Capability)> Verbs =
    [
        (AiVerb.Chat, typeof(IChat), AiCapability.Chat),
        (AiVerb.Embed, typeof(IEmbed), "Embedding"),
        (AiVerb.Imagine, typeof(IImagine), AiCapability.Imagine),
        (AiVerb.Edit, typeof(IEdit), AiCapability.Edit),
        (AiVerb.Transcribe, typeof(ITranscribe), AiCapability.Transcribe),
        (AiVerb.Speak, typeof(ISpeak), AiCapability.Speak),
        (AiVerb.Rerank, typeof(IRerank), AiCapability.Rerank),
        (AiVerb.Evaluate, typeof(IEvaluate), AiCapability.Evaluate),
        (AiVerb.Ocr, typeof(IOcr), AiCapability.Ocr),
        (AiVerb.Render, typeof(IRender), AiCapability.Render)
    ];

    private const string ProvidersKey = "Koan:Providers:Ai";
    private const string LegacyProviderKey = "Koan:Ai:Provider";
    private const string LegacyVerbSection = "Koan:Ai:Providers";

    private readonly IServiceProvider _services;
    private readonly IConfiguration _configuration;
    private readonly AiOptions _options;
    private readonly AdapterGraph _graph;
    private readonly IAiSourceRegistry _sources;
    private readonly IAiEndpointCatalog _endpoints;
    private readonly InMemoryAdapterRegistry _adapters;
    private readonly IKoanRuntimeFactRecorder? _facts;
    private readonly ILogger _logger;

    public AiSourceComposition(
        IServiceProvider services,
        IConfiguration configuration,
        IOptions<AiOptions> options,
        AdapterGraph graph,
        IAiSourceRegistry sources,
        IAiEndpointCatalog endpoints,
        InMemoryAdapterRegistry adapters,
        IKoanRuntimeFactRecorder? facts = null,
        ILogger<AiSourceComposition>? logger = null)
    {
        _services = services;
        _configuration = configuration;
        _options = options.Value;
        _graph = graph;
        _sources = sources;
        _endpoints = endpoints;
        _adapters = adapters;
        _facts = facts;
        _logger = logger ?? (ILogger)NullLogger.Instance;
    }

    /// <summary>Composes every registered source once, at startup.</summary>
    public async Task Compose(CancellationToken ct)
    {
        var providers = Providers();
        var configured = Configured(providers);

        var candidates = new List<Candidate>(providers.Count);
        foreach (var provider in providers)
        {
            ct.ThrowIfCancellationRequested();
            var consent = configured.Values.Any(choice => Same(choice.Provider, provider.Id));
            candidates.Add(await Check(provider, consent, ct).ConfigureAwait(false));
        }

        var winners = Elect(candidates, configured);
        var electedBy = winners
            .GroupBy(static winner => winner.Candidate.Provider.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static group => group.Key, static group => (IReadOnlySet<AiVerb>)group
                .Select(static winner => winner.Verb).ToHashSet(), StringComparer.OrdinalIgnoreCase);

        var serving = new List<IAiProvider>();
        foreach (var candidate in candidates)
        {
            var elected = electedBy.GetValueOrDefault(candidate.Provider.Id) ?? new HashSet<AiVerb>();
            Declare(candidate, elected);
            _endpoints.Register(Descriptor(candidate));
            if (candidate.Usable || elected.Count > 0 || _sources.HasSource(candidate.Provider.Id))
            {
                Register(candidate);
                serving.Add(candidate.Provider);
            }
        }

        _adapters.Compile(serving);
        Pin(winners, configured);
        Report(winners, candidates);
    }

    // ---- registration ------------------------------------------------------------------------------------------

    private IReadOnlyList<IAiProvider> Providers()
    {
        var providers = new List<IAiProvider>();
        foreach (var provider in _services.GetServices<IAiProvider>())
        {
            if (providers.Any(existing => ReferenceEquals(existing, provider))) continue;
            if (providers.FirstOrDefault(existing => Same(existing.Id, provider.Id)) is { } twin)
            {
                throw new InvalidOperationException(
                    $"Two AI adapters claim the provider name '{provider.Id}': {twin.GetType().FullName} and " +
                    $"{provider.GetType().FullName}. A provider name elects one adapter; give each its own.");
            }

            providers.Add(provider);
        }

        return providers;
    }

    // ---- local check: no model call (Ai§7, election step 2) -----------------------------------------------------

    private async Task<Candidate> Check(IAiProvider provider, bool configured, CancellationToken ct)
    {
        var profile = provider.Ai;
        var allowed = profile.Gate is not { } magic ||
                      KoanEnv.Gate.Announce(configured ? magic with { Consent = true } : magic, _logger);
        if (!allowed)
        {
            return new Candidate(provider, Allowed: false, Usable: false, Route: null, Discovered: false,
                AiEndpointState.Unavailable, $"The environment gate refused '{profile.Gate!.Value.Capability}' here.",
                profile.Gate.Value.Remedy);
        }

        var route = ExplicitRoute(provider.Id) ?? profile.Route;
        var credential = profile.Node.Credential;
        var keyed = credential.Need != CredentialNeed.Required || credential.TryResolve(_configuration, out _, out _);
        if (!keyed)
        {
            return new Candidate(provider, true, false, route, false, AiEndpointState.Unauthenticated,
                $"No credential was found for '{provider.Id}'.",
                $"Provide it through one of: {string.Join(", ", credential.Sources)}.");
        }

        if (provider is not IAdapterProbe probe)
            return new Candidate(provider, true, true, route, false, AiEndpointState.Functional, null, null);

        if (string.IsNullOrWhiteSpace(route))
        {
            return new Candidate(provider, true, false, null, false, AiEndpointState.Unavailable,
                $"No route is configured for '{provider.Id}'.", $"Configure where {provider.Name} is.");
        }

        if (Uri.TryCreate(route, UriKind.Absolute, out var intent) && Same(intent.Scheme, "zen-garden"))
            route = await Intent(provider, route, ct).ConfigureAwait(false);

        if (Same(route, "auto"))
        {
            var found = await Discover(provider, ct).ConfigureAwait(false);
            return found is null
                ? new Candidate(provider, true, false, null, false, AiEndpointState.Unavailable,
                    $"Discovery found no {provider.Name}.",
                    $"Start {provider.Name} where discovery looks, or configure its endpoint.")
                : new Candidate(provider, true, true, found, true, AiEndpointState.Functional, $"Discovered at {found}.", null);
        }

        if (profile.Transport != AiTransport.Subscription)
            return new Candidate(provider, true, true, route, false, AiEndpointState.Functional, null, null);

        // A subscription CLI is usable when it is installed and signed in: its probe answers that, and runs no model.
        var answer = await ProbeResult.Within(probe, route, profile.Node.Timeout, _graph.Time, ct).ConfigureAwait(false);
        var signedIn = answer.Reachable ||
                       (answer.Reason == AdapterReason.Unauthenticated && credential.TryResolve(_configuration, out _, out _));
        return signedIn
            ? new Candidate(provider, true, true, route, false, AiEndpointState.Functional, answer.Message, null)
            : new Candidate(provider, true, false, route, false,
                answer.Reason == AdapterReason.Unauthenticated ? AiEndpointState.Unauthenticated : AiEndpointState.Unavailable,
                answer.Message, answer.Correction);
    }

    // The first member of an explicitly configured source of this provider (Koan:Ai:Sources) is its route.
    private string? ExplicitRoute(string provider)
        => _sources.TryGetSource(provider, out var source) && source is not null
            ? source.Members.OrderBy(static member => member.Order)
                .Select(static member => member.ConnectionString)
                .FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value))
            : null;

    // Discovery is a development convenience: production is the gate (MESS-0026).
    private async Task<string?> Discover(IAiProvider provider, CancellationToken ct)
    {
        var allowed = _options.AutoDiscoveryEnabled && KoanEnv.Gate.Allows(new KoanMagic(
            Capability: $"{provider.Name} endpoint auto-discovery",
            Risk: "Koan probes well-known local addresses and adopts whatever answers, which in production means the " +
                  "model serving your users is whatever happened to be listening.",
            Remedy: "configure the endpoint explicitly, or set Koan:Ai:AllowDiscoveryInNonDev to accept discovery there",
            Consent: _options.AllowDiscoveryInNonDev));
        if (!allowed || _services.GetService<IServiceDiscoveryCoordinator>() is not { } discovery) return null;

        var found = await discovery.DiscoverService(provider.Id, Context(provider), ct).ConfigureAwait(false);
        return found.IsSuccessful && !string.IsNullOrWhiteSpace(found.ServiceUrl) ? found.ServiceUrl : null;
    }

    // An explicit Zen Garden intent is a placement the host must satisfy: resolved here, or startup fails with why.
    private async Task<string> Intent(IAiProvider provider, string intent, CancellationToken ct)
    {
        var discovery = _services.GetService<IServiceDiscoveryCoordinator>();
        if (discovery is not null)
        {
            var found = await discovery.ResolveServiceIntent(provider.Id, intent, Context(provider), ct).ConfigureAwait(false);
            if (found.IsSuccessful && !string.IsNullOrWhiteSpace(found.ServiceUrl)) return found.ServiceUrl;
        }

        throw new InvalidOperationException(
            $"{provider.Name}: the explicit Zen Garden intent could not be satisfied. Reference and enable Koan.ZenGarden " +
            $"with a ready {provider.Name} offering, choose automatic discovery, or configure a native HTTP endpoint.");
    }

    private DiscoveryContext Context(IAiProvider provider) => new()
    {
        OrchestrationMode = KoanEnv.OrchestrationMode,
        Configuration = _configuration,
        HealthCheckTimeout = provider.Ai.Node.Timeout,
        Time = _graph.Time
    };

    // ---- election (Ai§7) ----------------------------------------------------------------------------------------

    private IReadOnlyDictionary<AiVerb, Choice> Configured(IReadOnlyList<IAiProvider> providers)
    {
        var choices = new Dictionary<AiVerb, Choice>();
        var global = _configuration[ProvidersKey] is { Length: > 0 } value ? (value, ProvidersKey)
            : _configuration[LegacyProviderKey] is { Length: > 0 } legacy ? (legacy, LegacyProviderKey)
            : default((string, string)?);

        // Lowest precedence first: the category's own source, then the legacy verb section, then the switchboard.
        var verbs = new List<(string Capability, string Provider, string Key)>();
        Add(verbs, "Chat", _options.Chat.Source, "Koan:Ai:Chat:Source");
        Add(verbs, "Embedding", _options.Embed.Source, "Koan:Ai:Embed:Source");
        Add(verbs, AiCapability.Ocr, _options.Ocr.Source, "Koan:Ai:Ocr:Source");
        foreach (var child in _configuration.GetSection(LegacyVerbSection).GetChildren())
            Add(verbs, AiCapabilityAliases.Normalize(child.Key), child.Value, $"{LegacyVerbSection}:{child.Key}");
        foreach (var child in _configuration.GetSection(ProvidersKey).GetChildren())
            Add(verbs, AiCapabilityAliases.Normalize(child.Key), child.Value, $"{ProvidersKey}:{child.Key}");
        foreach (var child in _configuration.GetSection("Koan:Providers").GetChildren())
        {
            if (child.Key.StartsWith("Ai.", StringComparison.OrdinalIgnoreCase) && child.Key.Length > 3)
                Add(verbs, AiCapabilityAliases.Normalize(child.Key[3..]), child.Value, $"Koan:Providers:{child.Key}");
        }

        foreach (var (capability, provider, key) in verbs)
        {
            var named = Known(providers, provider, key);
            var verb = Verbs.FirstOrDefault(each => Same(each.Capability, capability));
            if (verb.Interface is not null)
            {
                if (!verb.Interface.IsInstanceOfType(named))
                {
                    var usable = providers.Where(verb.Interface.IsInstanceOfType).Select(static p => p.Id).ToArray();
                    throw new InvalidOperationException(
                        $"{key} names '{provider}', which does not support capability '{verb.Verb}'. Usable sources for " +
                        $"'{verb.Verb}': {(usable.Length == 0 ? "none (reference a connector that offers it)" : string.Join(", ", usable))}.");
                }

                choices[verb.Verb] = new Choice(named.Id, key, capability);
            }
            else
            {
                Pins.Add((capability, named.Id));
            }
        }

        if (global is { } chosen)
        {
            var named = Known(providers, chosen.Item1, chosen.Item2);
            GlobalChoice = named.Id;
            foreach (var verb in Verbs.Where(verb => verb.Interface.IsInstanceOfType(named) && !choices.ContainsKey(verb.Verb)))
                choices[verb.Verb] = new Choice(named.Id, chosen.Item2, verb.Capability);
        }

        foreach (var verb in Verbs.Where(verb => !choices.ContainsKey(verb.Verb)))
        {
            // The in-memory test double is the test author's explicit choice, elected as configuration is.
            if (providers.OfType<InMemoryAiAdapter>().FirstOrDefault() is { } fake && verb.Interface.IsInstanceOfType(fake))
                choices[verb.Verb] = new Choice(fake.Id, "AddInMemoryAi", verb.Capability);
        }

        return choices;

        static void Add(List<(string, string, string)> into, string capability, string? provider, string key)
        {
            if (string.IsNullOrWhiteSpace(provider)) return;
            into.RemoveAll(each => Same(each.Item1, capability));
            into.Add((capability, provider.Trim(), key));
        }
    }

    private List<(string Capability, string Provider)> Pins { get; } = [];

    private string? GlobalChoice { get; set; }

    private static IAiProvider Known(IReadOnlyList<IAiProvider> providers, string name, string key)
        => providers.FirstOrDefault(provider => Same(provider.Id, name)) ?? throw new InvalidOperationException(
            $"{key} names the AI source '{name}', which no referenced connector provides. Known sources: " +
            $"{(providers.Count == 0 ? "none (reference a Koan.AI.Connector package)" : string.Join(", ", providers.Select(static p => p.Id)))}.");

    private static List<Winner> Elect(IReadOnlyList<Candidate> candidates, IReadOnlyDictionary<AiVerb, Choice> configured)
    {
        var winners = new List<Winner>();
        foreach (var (verb, contract, _) in Verbs)
        {
            if (configured.TryGetValue(verb, out var choice))
            {
                var named = candidates.First(candidate => Same(candidate.Provider.Id, choice.Provider));
                winners.Add(new Winner(verb, named, choice.Key == "AddInMemoryAi" ? "test-double" : "configured",
                    $"configured by {choice.Key}"));
                continue;
            }

            // Usable sources only; a subscription CLI first, then the rest by priority (Ai§7, steps 2 and 3).
            var usable = candidates
                .Where(candidate => candidate.Usable && contract.IsInstanceOfType(candidate.Provider))
                .OrderByDescending(static candidate => candidate.Provider.Ai.Transport == AiTransport.Subscription)
                .ThenByDescending(static candidate => candidate.Provider.Ai.Priority)
                .ThenBy(static candidate => candidate.Provider.Id, StringComparer.Ordinal)
                .FirstOrDefault();
            if (usable is null) continue;

            winners.Add(usable.Provider.Ai.Transport == AiTransport.Subscription
                ? new Winner(verb, usable, "signed-in-cli", "a usable subscription CLI goes first")
                : new Winner(verb, usable, "priority",
                    $"the highest priority ({usable.Provider.Ai.Priority}) among usable sources, with no usable CLI"));
        }

        return winners;
    }

    // ---- declaration --------------------------------------------------------------------------------------------

    private void Declare(Candidate candidate, IReadOnlySet<AiVerb> elected)
    {
        var provider = candidate.Provider;
        var profile = provider.Ai;
        var catalog = new AiModelCatalog(provider, _graph.Time);
        NodeDeclaration declaration;
        if (candidate.Usable || elected.Count > 0)
        {
            declaration = new NodeDeclaration(AiSourceSlot.NodeId(provider.Id), "ai")
            {
                Required = elected.Count > 0,
                Route = candidate.Allowed ? candidate.Route : null,
                DiscoveryService = provider.Id,
                Owner = candidate.Allowed ? provider : null,
                Profile = profile.Node,
                Steps = candidate.Allowed
                    ? [new CatalogStep(provider, catalog)]
                    : [new Refused(candidate.Detail!, candidate.Correction ?? "Allow it in this environment.")]
            };
        }
        else
        {
            // Not usable here and not elected: the node says why, and is not in use.
            declaration = new NodeDeclaration(AiSourceSlot.NodeId(provider.Id), "ai")
            {
                Profile = new AdapterProfile { Timeout = profile.Node.Timeout },
                Steps = [new Unused(candidate.Detail ?? $"'{provider.Id}' is not usable here.",
                    candidate.Correction ?? $"Configure {provider.Name}.")]
            };
        }

        var node = _graph.Declare(declaration);
        AiSourceSlot.Attach(node, provider, catalog, candidate.Allowed, elected);
    }

    private void Register(Candidate candidate)
    {
        var provider = candidate.Provider;
        if (_sources.HasSource(provider.Id)) return;

        var capabilities = SourceMap(provider);
        var origin = candidate.Discovered ? "auto-discovery" : "composition";
        _sources.RegisterSource(new AiSourceDefinition
        {
            Name = provider.Id,
            Provider = provider.Id,
            Priority = provider.Ai.Priority,
            Policy = "Fallback",
            Origin = origin,
            IsAutoDiscovered = candidate.Discovered,
            Capabilities = capabilities,
            Members =
            [
                new AiMemberDefinition
                {
                    Name = $"{provider.Id}::member-1",
                    ConnectionString = candidate.Route is { Length: > 0 } route && Uri.TryCreate(route, UriKind.Absolute, out var uri)
                        && uri.Scheme is "http" or "https" ? route.TrimEnd('/') : $"{Scheme(provider.Ai.Transport)}://{provider.Id}",
                    Order = 0,
                    Capabilities = capabilities,
                    Origin = origin,
                    IsAutoDiscovered = candidate.Discovered
                }
            ]
        });
    }

    /// <summary>The source's capability map routing reads (RA6): the derived capability names, each with the default
    /// model of its verb and, for embedding, the dimension the profile states.</summary>
    internal static IReadOnlyDictionary<string, AiCapabilityConfig> SourceMap(IAiProvider provider)
    {
        var profile = provider.Ai;
        var map = new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in AiCapabilities.Of(provider))
        {
            var verb = VerbOf(name);
            var model = verb is { } each && profile.DefaultModels.TryGetValue(each, out var named) ? named : string.Empty;
            var key = Same(name, AiCapability.Embed) ? "Embedding" : name;
            map[key] = new AiCapabilityConfig
            {
                Model = model,
                Dimensions = verb == AiVerb.Embed ? profile.DefaultLimits.Dimension ?? 0 : 0,
                AutoDownload = false
            };
        }

        return map;
    }

    private static AiVerb? VerbOf(string capability) => capability switch
    {
        AiCapability.Chat or AiCapability.Vision or AiCapability.AudioIn or AiCapability.PdfIn or AiCapability.Streaming
            or AiCapability.Tools or AiCapability.JsonSchema => AiVerb.Chat,
        AiCapability.Embed or AiCapability.BatchEmbed => AiVerb.Embed,
        _ => Enum.TryParse<AiVerb>(capability, ignoreCase: true, out var verb) ? verb : null
    };

    private static string Scheme(AiTransport transport) => transport switch
    {
        AiTransport.Subscription => "cli",
        AiTransport.Cloud => "cloud",
        _ => "local"
    };

    private AiEndpointDescriptor Descriptor(Candidate candidate)
    {
        var provider = candidate.Provider;
        return new AiEndpointDescriptor(
            Id: provider.Id,
            Name: provider.Name,
            ProviderFamily: provider.Type,
            Transport: Scheme(provider.Ai.Transport),
            State: candidate.State,
            Version: null,
            Capabilities: AiCapabilities.Of(provider).OrderBy(static name => name, StringComparer.OrdinalIgnoreCase).ToArray(),
            BaselinePriority: provider.Ai.Priority,
            SetupHint: candidate.Correction,
            Detail: candidate.Detail);
    }

    private void Pin(IReadOnlyList<Winner> winners, IReadOnlyDictionary<AiVerb, Choice> configured)
    {
        if (GlobalChoice is { } global) _endpoints.SetSelectedSource(global);
        foreach (var (capability, provider) in Pins) _endpoints.SetSelectedSource(provider, capability);
        foreach (var winner in winners)
            _endpoints.SetSelectedSource(winner.Candidate.Provider.Id, Verbs.First(verb => verb.Verb == winner.Verb).Capability);
    }

    // ---- facts --------------------------------------------------------------------------------------------------

    private void Report(IReadOnlyList<Winner> winners, IReadOnlyList<Candidate> candidates)
    {
        foreach (var winner in winners)
        {
            var provider = winner.Candidate.Provider;
            var code = $"ai.elected.{winner.Verb.ToString().ToLowerInvariant()}";
            _facts?.Record(new KoanFactDescriptor(
                Code: code,
                Kind: KoanFactKind.Election,
                State: KoanFactState.Selected,
                Subject: $"ai:{winner.Verb.ToString().ToLowerInvariant()}",
                Summary: $"{winner.Verb} elected source '{provider.Id}' (transport={Scheme(provider.Ai.Transport)}, " +
                         $"priority={provider.Ai.Priority}): {winner.Why}.",
                ReasonCode: winner.Reason,
                Correction: null,
                Source: "Sylin.Koan.AI",
                CorrelationId: code));
        }

        var judge = winners.FirstOrDefault(static w => w.Verb == AiVerb.Evaluate) is { } evaluate ? (evaluate, evaluate.Reason)
            : winners.FirstOrDefault(static w => w.Verb == AiVerb.Rerank) is { } rerank ? (rerank, rerank.Reason)
            : winners.FirstOrDefault(static w => w.Verb == AiVerb.Chat) is { } chat ? (chat, "chat-fallback")
            : default((Winner, string)?);
        if (judge is { } elected)
        {
            _facts?.Record(new KoanFactDescriptor(
                Code: "ai.elected.judge",
                Kind: KoanFactKind.Election,
                State: KoanFactState.Selected,
                Subject: "ai:judge",
                Summary: $"Judge elected source '{elected.Item1.Candidate.Provider.Id}' through {elected.Item1.Verb}.",
                ReasonCode: elected.Item2,
                Correction: null,
                Source: "Sylin.Koan.AI",
                CorrelationId: "ai.elected.judge"));
        }

        if (winners.Count == 0)
        {
            KoanLog.BootInfo(_logger, "ai.election", "none",
                ("sources", string.Join(", ", candidates.Select(static c => $"{c.Provider.Id}={c.State}"))));
            return;
        }

        KoanLog.BootInfo(_logger, "ai.election", string.Join(", ", winners.Select(static w => $"{w.Verb}={w.Candidate.Provider.Id}")),
            winners.Select(static w => ((string Key, object? Value))(w.Verb.ToString().ToLowerInvariant(), $"{w.Candidate.Provider.Id} ({w.Reason})"))
                .ToArray());
    }

    private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    // ---- steps --------------------------------------------------------------------------------------------------

    /// <summary>Reads the catalog at validate (T3). A default model an authoritative catalog does not list degrades the
    /// node; a listing that fails degrades it too, and first use reads again.</summary>
    private sealed class CatalogStep(IAiProvider provider, AiModelCatalog catalog) : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Validate;
        public int Order => 0;
        public string Id => "ai.catalog";

        public async ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
        {
            try
            {
                var snapshot = await catalog.Read(ct).ConfigureAwait(false);
                if (!snapshot.Authoritative) return StepVerdict.Fine;
                var missing = provider.Ai.DefaultModels.Values
                    .Where(static model => !string.IsNullOrWhiteSpace(model))
                    .Where(model => snapshot.Find(model) is null)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                return missing.Length == 0
                    ? StepVerdict.Fine
                    : StepVerdict.Degraded(AdapterReason.MissingDependency,
                        $"{provider.Name} does not list its default model{(missing.Length == 1 ? "" : "s")} '{string.Join("', '", missing)}'.",
                        "Load the model on the server, or set the default model to one it lists.");
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                return StepVerdict.Degraded(AdapterReason.MissingDependency,
                    $"{provider.Name} could not list its models: {error.Message}",
                    "Check that the source answers its model listing with this credential.");
            }
        }
    }

    /// <summary>The environment gate refused an elected source: it stays required, and says why.</summary>
    private sealed class Refused(string message, string correction) : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Validate;
        public int Order => 0;
        public string Id => "ai.gate";

        public ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
            => ValueTask.FromResult(StepVerdict.CouldNot(AdapterReason.Disabled, message, correction, untilChanged: true));
    }

    /// <summary>A source neither usable nor elected: not configured for use here, with election's reason.</summary>
    private sealed class Unused(string message, string correction) : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Validate;
        public int Order => 0;
        public string Id => "ai.unused";

        public ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
            => ValueTask.FromResult(StepVerdict.CouldNot(AdapterReason.NotConfigured, message, correction, untilChanged: true));
    }

    private sealed record Candidate(
        IAiProvider Provider,
        bool Allowed,
        bool Usable,
        string? Route,
        bool Discovered,
        AiEndpointState State,
        string? Detail,
        string? Correction);

    private sealed record Choice(string Provider, string Key, string Capability);

    private sealed record Winner(AiVerb Verb, Candidate Candidate, string Reason, string Why);
}
