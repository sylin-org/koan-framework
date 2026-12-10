using Koan.AI.Catalog;
using Koan.AI.Cli;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Options;
using Koan.AI.Limits;
using Koan.AI.Routing;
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
/// check of static facts says whether it is usable (a key resolves, a CLI's executable resolves and it is signed in by
/// its own indicators), election writes one record per verb, and each source's node is declared with its
/// <see cref="AiSourceSlot"/>, required when elected. Compose probes nothing: the node's probe runs at reach. A
/// configuration problem never throws: it becomes the verb's record, the node's verdict or a rejected fact.
/// </summary>
internal sealed class AiSourceComposition
{
    /// <summary>The verbs, with the interface that carries each.</summary>
    internal static readonly IReadOnlyList<(AiVerb Verb, Type Interface)> Verbs =
    [
        (AiVerb.Chat, typeof(IChat)),
        (AiVerb.Embed, typeof(IEmbed)),
        (AiVerb.Imagine, typeof(IImagine)),
        (AiVerb.Edit, typeof(IEdit)),
        (AiVerb.Transcribe, typeof(ITranscribe)),
        (AiVerb.Speak, typeof(ISpeak)),
        (AiVerb.Rerank, typeof(IRerank)),
        (AiVerb.Evaluate, typeof(IEvaluate)),
        (AiVerb.Ocr, typeof(IOcr)),
        (AiVerb.Render, typeof(IRender))
    ];

    // Ai§7: configuration names a source by these two keys only, the whole layer by Koan:Providers:Ai and one verb by
    // Koan:Providers:Ai.<Verb>.
    private const string ProvidersKey = "Koan:Providers:Ai";
    private const string ProvidersSection = "Koan:Providers";
    private const string VerbPrefix = "Ai.";

    // A source's servers are listed in its adapter's own route setting, each a child of the source's node. This key is
    // read here only to refuse it, so a configuration written for it is never ignored silently.
    private const string NamedSourcesSection = "Koan:Ai:Sources";

    // Keys that once chose a source, read here only to refuse them with the key that replaced each, so a configuration
    // that elected before never changes its election silently.
    private const string RemovedProviderKey = "Koan:Ai:Provider";
    private const string RemovedVerbSection = "Koan:Ai:Providers";
    private static readonly (string Key, AiVerb Verb)[] RemovedCategorySources =
    [
        ("Koan:Ai:Chat:Source", AiVerb.Chat),
        ("Koan:Ai:Embed:Source", AiVerb.Embed),
        ("Koan:Ai:Ocr:Source", AiVerb.Ocr)
    ];

    private readonly IServiceProvider _services;
    private readonly IConfiguration _configuration;
    private readonly AiOptions _options;
    private readonly AdapterGraph _graph;
    private readonly AiElection _election;
    private readonly IKoanRuntimeFactRecorder? _facts;
    private readonly ILogger _logger;
    private readonly KoanEnvironment _environment;

    public AiSourceComposition(
        IServiceProvider services,
        IConfiguration configuration,
        IOptions<AiOptions> options,
        AdapterGraph graph,
        AiElection election,
        IKoanRuntimeFactRecorder? facts = null,
        ILogger<AiSourceComposition>? logger = null,
        KoanEnvironment? environment = null)
    {
        _services = services;
        _configuration = configuration;
        // The posture of the host composing these sources: environment, consent and orchestration from one owner.
        _environment = environment ?? new KoanEnvironment(configuration, services.GetService<Microsoft.Extensions.Hosting.IHostEnvironment>());
        _options = options.Value;
        _graph = graph;
        _election = election;
        _facts = facts;
        _logger = logger ?? (ILogger)NullLogger.Instance;
    }

    /// <summary>The interface that carries <paramref name="verb"/>.</summary>
    internal static Type InterfaceOf(AiVerb verb) => Verbs.First(each => each.Verb == verb).Interface;

    /// <summary>Composes every registered source once, at startup.</summary>
    public async Task Compose(CancellationToken ct)
    {
        var (providers, claimed) = Providers();
        var named = NamedSources(providers);
        var configured = Configured(providers);

        // Each source's check stands alone, and a discovery waits on the network, so every check runs at once and the
        // host waits for the slowest, not for their sum. Candidates keep the providers' order.
        var candidates = await Task.WhenAll(providers.Select(provider =>
        {
            if (claimed.TryGetValue(provider.Id, out var claim)) return Task.FromResult(claim);
            if (named.TryGetValue(provider.Id, out var refusal)) return Task.FromResult(refusal);
            var consent = configured.Values.Any(choice => Same(choice.Provider, provider.Id));
            return Check(provider, consent, ct);
        })).ConfigureAwait(false);

        var records = Elect(candidates, configured);
        var callers = ElectForCallers(candidates, configured);
        var required = records
            .Where(static record => record.Source is not null)
            .Select(static record => record.Source!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in candidates) Declare(candidate, required.Contains(candidate.Provider.Id));
        _election.Compose(records, callers);
        Report(records, candidates);
    }

    // ---- registration ------------------------------------------------------------------------------------------

    // One provider name, one source: a second adapter claiming a name gets no node, and the first's node says why.
    private (IReadOnlyList<IAiProvider> Providers, IReadOnlyDictionary<string, Candidate> Claimed) Providers()
    {
        var providers = new List<IAiProvider>();
        var twins = new Dictionary<string, List<IAiProvider>>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in _services.GetServices<IAiProvider>())
        {
            if (providers.Any(existing => ReferenceEquals(existing, provider))) continue;
            if (providers.FirstOrDefault(existing => Same(existing.Id, provider.Id)) is { } first)
            {
                if (!twins.TryGetValue(first.Id, out var claimants)) twins[first.Id] = claimants = [first];
                claimants.Add(provider);
                continue;
            }

            providers.Add(provider);
        }

        var claimed = new Dictionary<string, Candidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, claimants) in twins)
        {
            var message = $"Two AI adapters claim the provider name '{id}': " +
                          $"{string.Join(" and ", claimants.Select(static claimant => claimant.GetType().FullName))}.";
            const string correction = "Give each adapter its own provider name.";
            claimed[id] = new Candidate(claimants[0], Usable: false, Routes: [], message, correction,
                new Verdict("ai.claim", AdapterReason.Misconfigured, message, correction));
        }

        return (providers, claimed);
    }

    // Anything under Koan:Ai:Sources is refused, never ignored: a child that names a known source's provider makes that
    // source's node Misconfigured, naming the adapter's own route setting; any other child is a rejected fact and a boot
    // warning with the same correction.
    private IReadOnlyDictionary<string, Candidate> NamedSources(IReadOnlyList<IAiProvider> providers)
    {
        var refused = new Dictionary<string, Candidate>(StringComparer.OrdinalIgnoreCase);
        var section = _configuration.GetSection(NamedSourcesSection);
        var children = section.GetChildren().ToArray();
        if (children.Length == 0 && !string.IsNullOrWhiteSpace(section.Value)) Refuse(NamedSourcesSection, null);

        foreach (var child in children)
        {
            var key = $"{NamedSourcesSection}:{child.Key}";
            var name = child["Provider"]?.Trim();
            var provider = string.IsNullOrWhiteSpace(name) ? null : providers.FirstOrDefault(each => Same(each.Id, name));
            if (provider is null)
            {
                Refuse(key, name);
                continue;
            }

            var message = $"{key} configures a named source for '{provider.Id}'; named AI sources are not read: a " +
                          "source lists its servers in its adapter's own route setting.";
            var correction = $"List {provider.Name}'s servers in {provider.Ai.RouteSetting ?? "its own connector settings"}, " +
                             $"in the order they are tried, and remove {key}.";
            KoanLog.BootWarning(_logger, "ai.sources", "refused", ("key", key), ("source", provider.Id), ("correction", correction));
            refused.TryAdd(provider.Id, new Candidate(provider, false, [], message, correction,
                new Verdict("ai.sources", AdapterReason.Misconfigured, message, correction)));
        }

        return refused;

        void Refuse(string key, string? name)
        {
            var message = (string.IsNullOrWhiteSpace(name)
                              ? $"{key} names no provider"
                              : $"{key} names the provider '{name}', which no referenced connector provides") +
                          "; named AI sources are not read: a source lists its servers in its adapter's own route setting.";
            var correction = $"Remove {key} and list the servers in the connector's own route setting instead (for " +
                             $"Ollama, the list Koan:Ai:Ollama:Endpoints). Known sources: " +
                             $"{(providers.Count == 0 ? "none" : string.Join(", ", providers.Select(static p => p.Id)))}.";
            KoanLog.BootWarning(_logger, "ai.sources", "refused", ("key", key), ("correction", correction));
            _facts?.Record(new KoanFactDescriptor(
                Code: "ai.sources.refused",
                Kind: KoanFactKind.Rejection,
                State: KoanFactState.Rejected,
                Subject: key,
                Summary: message,
                ReasonCode: "refused",
                Correction: correction,
                Source: "Sylin.Koan.AI",
                CorrelationId: key));
        }
    }

    // ---- local check: static facts, no probe (Ai§7, election step 2) --------------------------------------------

    private async Task<Candidate> Check(IAiProvider provider, bool configured, CancellationToken ct)
    {
        var profile = provider.Ai;
        if (profile.Misconfigured is { } problem)
        {
            // A route the adapter could not resolve from its configuration (two placements, several servers).
            return new Candidate(provider, false, [], problem.Message, problem.Correction,
                new Verdict("ai.route", AdapterReason.Misconfigured, problem.Message, problem.Correction));
        }

        var routes = profile.Routes;
        if (routes.Count > 1 && routes.Any(static each => Same(each, "auto")))
        {
            // Discovery finds one server; a list names each server it tries, so auto is allowed only alone.
            var setting = profile.RouteSetting ?? $"{provider.Name}'s route setting";
            var message = $"{setting} lists auto among {routes.Count} servers; auto discovers one server and is allowed " +
                          "only alone.";
            var correction = $"Name every server in {setting}, in the order they are tried, or set it to auto alone.";
            return new Candidate(provider, false, [], message, correction,
                new Verdict("ai.route", AdapterReason.Misconfigured, message, correction));
        }

        var allowed = profile.Gate is not { } magic ||
                      KoanEnv.Gate.Announce(configured ? magic with { Consent = true } : magic, _environment.Snapshot, _logger);
        if (!allowed)
        {
            var refused = $"The environment gate refused '{profile.Gate!.Value.Capability}' here.";
            var remedy = profile.Gate.Value.Remedy ?? "Allow it in this environment.";
            return new Candidate(provider, false, [], refused, remedy,
                new Verdict("ai.gate", AdapterReason.Disabled, refused, remedy));
        }

        var credential = profile.Node.Credential;
        var keyed = credential.Need != CredentialNeed.Required || credential.TryResolve(_configuration, out _, out _);
        if (!keyed)
        {
            return new Candidate(provider, false, routes,
                $"No credential was found for '{provider.Id}'.",
                $"Provide it through one of: {string.Join(", ", credential.Sources)}.");
        }

        if (provider is not IAdapterProbe)
            return new Candidate(provider, true, routes, null, null);

        if (routes.Count == 0 || routes.Any(string.IsNullOrWhiteSpace))
        {
            return new Candidate(provider, false, [],
                $"No route is configured for '{provider.Id}'.", $"Configure where {provider.Name} is.");
        }

        // Each Zen Garden intent is a placement the host must satisfy, resolved here.
        var placed = new string[routes.Count];
        for (var i = 0; i < routes.Count; i++)
        {
            if (!ServiceIntent.Is(routes[i]))
            {
                placed[i] = routes[i];
                continue;
            }

            if (await Intent(provider, routes[i], ct).ConfigureAwait(false) is not { } resolved)
            {
                var message = $"{provider.Name}: the explicit Zen Garden intent could not be satisfied.";
                var correction = $"Reference and enable Koan.ZenGarden with a ready {provider.Name} offering, choose " +
                                 "automatic discovery, or configure a native HTTP endpoint.";
                return new Candidate(provider, false, [], message, correction,
                    new Verdict("ai.intent", AdapterReason.MissingDependency, message, correction));
            }

            placed[i] = resolved;
        }

        if (placed.Length > 1) return new Candidate(provider, true, placed, null, null);

        var route = placed[0];
        if (Same(route, "auto"))
        {
            var found = await Discover(provider, ct).ConfigureAwait(false);
            return found is null
                ? new Candidate(provider, false, [],
                    $"Discovery found no {provider.Name}.",
                    $"Start {provider.Name} where discovery looks, or configure its endpoint.")
                : new Candidate(provider, true, [found], $"Discovered at {found}.", null);
        }

        if (profile.Transport != AiTransport.Subscription || provider is not CliAdapterBase cli)
            return new Candidate(provider, true, placed, null, null);

        // A subscription CLI is usable when its executable resolves and one of its own auth indicators is present. This
        // reads the machine and starts no process; a key configured for the vendor never signs a CLI in. The probe
        // confirms at reach.
        var answer = cli.Check(route);
        return new Candidate(provider, answer.Reachable, placed, answer.Message, answer.Reachable ? null : answer.Correction,
            SignedOut: answer.Reason == AdapterReason.Unauthenticated);
    }

    // Discovery is a development convenience: production is the gate (MESS-0026).
    private async Task<string?> Discover(IAiProvider provider, CancellationToken ct)
    {
        var allowed = _options.AutoDiscoveryEnabled && KoanEnv.Gate.Allows(new KoanMagic(
            Capability: $"{provider.Name} endpoint auto-discovery",
            Risk: "Koan probes well-known local addresses and adopts whatever answers, which in production means the " +
                  "model serving your users is whatever happened to be listening.",
            Remedy: "configure the endpoint explicitly, or set Koan:Ai:AllowDiscoveryInNonDev to accept discovery there",
            Consent: _options.AllowDiscoveryInNonDev), _environment.Snapshot);
        if (!allowed || _services.GetService<IServiceDiscoveryCoordinator>() is not { } discovery) return null;

        var found = await discovery.DiscoverService(provider.Id, Context(provider), ct).ConfigureAwait(false);
        return found.IsSuccessful && !string.IsNullOrWhiteSpace(found.ServiceUrl) ? found.ServiceUrl : null;
    }

    // An explicit Zen Garden intent is a placement the host must satisfy: resolved here, or null and the node says why.
    private async Task<string?> Intent(IAiProvider provider, string intent, CancellationToken ct)
    {
        if (_services.GetService<IServiceDiscoveryCoordinator>() is not { } discovery) return null;
        var found = await discovery.ResolveServiceIntent(provider.Id, intent, Context(provider), ct).ConfigureAwait(false);
        return found.IsSuccessful && !string.IsNullOrWhiteSpace(found.ServiceUrl) ? found.ServiceUrl : null;
    }

    private DiscoveryContext Context(IAiProvider provider) => new()
    {
        OrchestrationMode = _environment.Snapshot.OrchestrationMode,
        Configuration = _configuration,
        HealthCheckTimeout = provider.Ai.Node.Timeout,
        Time = _graph.Time
    };

    // ---- election (Ai§7) ----------------------------------------------------------------------------------------

    private IReadOnlyDictionary<AiVerb, Choice> Configured(IReadOnlyList<IAiProvider> providers)
    {
        RefuseRemoved();

        // A verb's own key first; Koan:Providers:Ai fills every other verb the named source carries.
        var choices = new Dictionary<AiVerb, Choice>();
        foreach (var child in _configuration.GetSection(ProvidersSection).GetChildren())
        {
            if (!child.Key.StartsWith(VerbPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            var key = $"{ProvidersSection}:{child.Key}";
            var name = child.Key[VerbPrefix.Length..];
            if (VerbNamed(name) is not { } verb)
            {
                RefuseName(key, name);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(child.Value)) choices[verb] = Choose(providers, verb, child.Value.Trim(), key);
        }

        if (_configuration[ProvidersKey] is { } value && !string.IsNullOrWhiteSpace(value))
        {
            var chosen = value.Trim();
            var named = providers.FirstOrDefault(provider => Same(provider.Id, chosen));
            foreach (var (verb, contract) in Verbs)
            {
                if (choices.ContainsKey(verb)) continue;
                if (named is null) choices[verb] = Unknown(providers, chosen, ProvidersKey);
                else if (contract.IsInstanceOfType(named)) choices[verb] = new Choice(named.Id, ProvidersKey, null, null);
            }
        }

        return choices;
    }

    // An AiVerb name, matched case-insensitively; nothing else names a verb.
    private static AiVerb? VerbNamed(string name)
    {
        foreach (var (verb, _) in Verbs)
            if (Same(verb.ToString(), name.Trim())) return verb;
        return null;
    }

    private static string VerbNames => string.Join(", ", Verbs.Select(static each => each.Verb));

    // Koan:Providers:Ai.<Name> whose name is not a verb: that name's record is refused, and no verb changes.
    private void RefuseName(string key, string name)
    {
        var shown = string.IsNullOrWhiteSpace(name) ? "(empty)" : name.Trim();
        var code = $"ai.elected.{shown.ToLowerInvariant()}";
        var correction = $"'{shown}' is not an AI verb; use one of: {VerbNames}.";
        KoanLog.BootWarning(_logger, "ai.election", "refused", ("key", key), ("correction", correction));
        _facts?.Record(new KoanFactDescriptor(
            Code: code,
            Kind: KoanFactKind.Election,
            State: KoanFactState.Rejected,
            Subject: $"ai:{shown.ToLowerInvariant()}",
            Summary: $"{key} names '{shown}', which is not an AI verb; it elects nothing.",
            ReasonCode: "refused",
            Correction: correction,
            Source: "Sylin.Koan.AI",
            CorrelationId: code));
    }

    // Every removed key still present is a rejected fact naming the key that replaced it. It elects nothing.
    private void RefuseRemoved()
    {
        if (_configuration[RemovedProviderKey] is { } provider && !string.IsNullOrWhiteSpace(provider))
            Refuse(RemovedProviderKey, ProvidersKey, provider);

        var section = _configuration.GetSection(RemovedVerbSection);
        if (!string.IsNullOrWhiteSpace(section.Value)) Refuse(RemovedVerbSection, ProvidersKey, section.Value);
        foreach (var child in section.GetChildren())
            Refuse($"{RemovedVerbSection}:{child.Key}", Replacement(child.Key), child.Value);

        foreach (var (key, verb) in RemovedCategorySources)
        {
            if (_configuration[key] is { } source && !string.IsNullOrWhiteSpace(source))
                Refuse(key, $"{ProvidersKey}.{verb}", source);
        }

        // The section form Koan:Providers:Ai:<Name>; the dotted Koan:Providers:Ai.<Verb> is the one per-verb key.
        foreach (var child in _configuration.GetSection(ProvidersKey).GetChildren())
            Refuse($"{ProvidersKey}:{child.Key}", Replacement(child.Key), child.Value);

        static string Replacement(string name)
            => VerbNamed(name) is { } verb ? $"{ProvidersKey}.{verb}" : $"{ProvidersKey}.<Verb> (one of: {VerbNames})";

        void Refuse(string key, string replacement, string? value)
        {
            var message = $"{key} is no longer read: an AI source is named by {ProvidersKey} or {ProvidersKey}.<Verb>, " +
                          "so it elects nothing.";
            var correction = string.IsNullOrWhiteSpace(value)
                ? $"Use {replacement} instead, and remove {key}."
                : $"Set {replacement} = {value.Trim()} instead, and remove {key}.";
            KoanLog.BootWarning(_logger, "ai.election", "refused", ("key", key), ("correction", correction));
            _facts?.Record(new KoanFactDescriptor(
                Code: "ai.configuration.refused",
                Kind: KoanFactKind.Rejection,
                State: KoanFactState.Rejected,
                Subject: key,
                Summary: message,
                ReasonCode: "refused",
                Correction: correction,
                Source: "Sylin.Koan.AI",
                CorrelationId: key));
        }
    }

    private static Choice Choose(IReadOnlyList<IAiProvider> providers, AiVerb verb, string name, string key)
    {
        if (providers.FirstOrDefault(provider => Same(provider.Id, name)) is not { } named)
            return Unknown(providers, name, key);

        var contract = InterfaceOf(verb);
        if (contract.IsInstanceOfType(named)) return new Choice(named.Id, key, null, null);

        var usable = providers.Where(contract.IsInstanceOfType).Select(static provider => provider.Id).ToArray();
        return new Choice(null, key,
            $"{key} names '{name}', which does not support capability '{verb}'.",
            $"Usable sources for '{verb}': " +
            $"{(usable.Length == 0 ? "none (reference a connector that offers it)" : string.Join(", ", usable))}.");
    }

    private static Choice Unknown(IReadOnlyList<IAiProvider> providers, string name, string key)
        => new(null, key,
            $"{key} names the AI source '{name}', which no referenced connector provides.",
            $"Known sources: {(providers.Count == 0 ? "none (reference a Koan.AI.Connector package)" : string.Join(", ", providers.Select(static p => p.Id)))}.");

    private static List<AiElected> Elect(IReadOnlyList<Candidate> candidates, IReadOnlyDictionary<AiVerb, Choice> configured)
    {
        var records = new List<AiElected>(Verbs.Count);
        foreach (var (verb, contract) in Verbs)
            records.Add(ElectOne(verb, candidates.Where(candidate => contract.IsInstanceOfType(candidate.Provider)).ToArray(),
                configured.GetValueOrDefault(verb)));

        return records;
    }

    // AI-0050: the record each verb has for a prompt a remote caller wrote. The same rules over the sources that take
    // one (AiCallerReach); a configured source that does not take one is passed over, not refused, since configuration
    // chose it for the application's prompts. When only sources that do not take one offer the verb, the record is
    // refused and its correction names each one's consent setting.
    private static List<AiElected> ElectForCallers(IReadOnlyList<Candidate> candidates, IReadOnlyDictionary<AiVerb, Choice> configured)
    {
        var records = new List<AiElected>(Verbs.Count);
        foreach (var (verb, contract) in Verbs)
        {
            var offering = candidates.Where(candidate => contract.IsInstanceOfType(candidate.Provider)).ToArray();
            var choice = configured.GetValueOrDefault(verb);
            if (choice is { Provider: { } named } &&
                offering.FirstOrDefault(candidate => Same(candidate.Provider.Id, named)) is { } chosen &&
                !AiCallerReach.Serves(chosen.Provider.Ai))
            {
                choice = null;
            }

            var elected = ElectOne(verb, offering.Where(static candidate => AiCallerReach.Serves(candidate.Provider.Ai)).ToArray(), choice);
            var withheld = offering
                .Where(static candidate => candidate.Usable && !AiCallerReach.Serves(candidate.Provider.Ai))
                .ToArray();
            records.Add(elected.Source is not null || elected.Reason == "refused" || withheld.Length == 0
                ? elected
                : new AiElected(verb, null, "refused",
                    $"{string.Join(", ", withheld.Select(static candidate => $"'{candidate.Provider.Id}'"))} can act on the host " +
                    $"and take{(withheld.Length == 1 ? "s" : "")} only the application's prompts",
                    string.Join(" ", withheld.Select(static candidate => AiCallerReach.Remedy(candidate.Provider)))));
        }

        return records;
    }

    // One verb's record among the sources that offer it: the configured choice, else the usable sources, a subscription
    // CLI first, then the rest by priority (Ai§7, steps 2 and 3).
    private static AiElected ElectOne(AiVerb verb, IReadOnlyList<Candidate> offering, Choice? choice)
    {
        if (choice is not null)
        {
            return choice.Provider is null
                ? new AiElected(verb, null, "refused", choice.Why!, choice.Correction)
                : new AiElected(verb, choice.Provider, "configured", $"configured by {choice.Key}", null);
        }

        var usable = offering
            .Where(static candidate => candidate.Usable)
            .OrderByDescending(static candidate => candidate.Provider.Ai.Transport == AiTransport.Subscription)
            .ThenByDescending(static candidate => candidate.Provider.Ai.Priority)
            .ThenBy(static candidate => candidate.Provider.Id, StringComparer.Ordinal)
            .FirstOrDefault();
        if (usable is not null)
        {
            // An installed CLI that is not signed in says so, so a key that wins over it is no surprise.
            var unusable = offering
                .Where(static candidate => candidate.SignedOut)
                .Select(static candidate => $"{candidate.Provider.Id}: {candidate.Detail ?? "not usable"}")
                .ToArray();
            return usable.Provider.Ai.Transport == AiTransport.Subscription
                ? new AiElected(verb, usable.Provider.Id, "signed-in-cli", "a usable, signed-in subscription CLI goes first", null)
                : new AiElected(verb, usable.Provider.Id, "priority",
                    $"the highest priority ({usable.Provider.Ai.Priority}) among usable sources, with no usable CLI" +
                    (unusable.Length == 0 ? "" : $" ({string.Join("; ", unusable)})"), null);
        }

        return offering.Count == 0
            ? new AiElected(verb, null, "none", $"No referenced AI connector offers {verb}.",
                "Reference a Koan AI connector that offers it.")
            : new AiElected(verb, null, "none",
                $"No source that offers {verb} is usable here: " +
                string.Join("; ", offering.Select(static candidate =>
                    $"{candidate.Provider.Id}: {candidate.Detail ?? "not usable"}")),
                offering.Select(static candidate => candidate.Correction).FirstOrDefault(static text => text is not null)
                    ?? $"Configure one of: {string.Join(", ", offering.Select(static candidate => candidate.Provider.Id))}.");
    }

    // ---- declaration --------------------------------------------------------------------------------------------

    private void Declare(Candidate candidate, bool elected)
    {
        var provider = candidate.Provider;
        var profile = provider.Ai;
        var catalog = new AiModelCatalog(provider, _graph.Time);
        var id = AiSourceSlot.NodeId(provider.Id);
        NodeDeclaration declaration;
        if (candidate.Refusal is { } refusal)
        {
            // A source that cannot serve until its configuration changes: required when elected, and says why.
            declaration = new NodeDeclaration(id, "ai")
            {
                Required = elected,
                Profile = new AdapterProfile { Timeout = profile.Node.Timeout },
                Steps = [refusal]
            };
        }
        else if (candidate.Usable || elected)
        {
            declaration = new NodeDeclaration(id, "ai")
            {
                Required = elected,
                // One server is the node's own route; several are its route children, tried in declared order.
                Route = candidate.Routes.Count == 1 ? candidate.Routes[0] : null,
                Routes = candidate.Routes.Count > 1 ? candidate.Routes : [],
                DiscoveryService = provider.Id,
                Owner = provider,
                Profile = profile.Node,
                Steps = provider.ModelManager is { } manager
                    ? [new CatalogStep(provider, catalog), new ProvisionStep(provider, manager, catalog, _graph)]
                    : [new CatalogStep(provider, catalog)]
            };
        }
        else
        {
            // Not usable here and not elected: the node says why, and is not in use.
            declaration = new NodeDeclaration(id, "ai")
            {
                Profile = new AdapterProfile { Timeout = profile.Node.Timeout },
                Steps = [new Verdict("ai.unused", AdapterReason.NotConfigured,
                    candidate.Detail ?? $"'{provider.Id}' is not usable here.",
                    candidate.Correction ?? $"Configure {provider.Name}.")]
            };
        }

        AiSourceSlot.Attach(_graph.Declare(declaration), provider, catalog);
    }

    /// <summary>How a source reaches its model, in one word: <c>cli</c>, <c>cloud</c> or <c>local</c>.</summary>
    internal static string Scheme(AiTransport transport) => transport switch
    {
        AiTransport.Subscription => "cli",
        AiTransport.Cloud => "cloud",
        _ => "local"
    };

    // ---- facts --------------------------------------------------------------------------------------------------

    private void Report(IReadOnlyList<AiElected> records, IReadOnlyList<Candidate> candidates)
    {
        foreach (var record in records)
        {
            var verb = record.Verb.ToString().ToLowerInvariant();
            var code = $"ai.elected.{verb}";
            if (record.Source is { } source)
            {
                var provider = candidates.First(candidate => Same(candidate.Provider.Id, source)).Provider;
                _facts?.Record(new KoanFactDescriptor(
                    Code: code,
                    Kind: KoanFactKind.Election,
                    State: KoanFactState.Selected,
                    Subject: $"ai:{verb}",
                    Summary: $"{record.Verb} elected source '{provider.Id}' (transport={Scheme(provider.Ai.Transport)}, " +
                             $"priority={provider.Ai.Priority}): {record.Why}.",
                    ReasonCode: record.Reason,
                    Correction: null,
                    Source: "Sylin.Koan.AI",
                    CorrelationId: code));
            }
            else if (record.Reason == "refused")
            {
                _facts?.Record(new KoanFactDescriptor(
                    Code: code,
                    Kind: KoanFactKind.Election,
                    State: KoanFactState.Rejected,
                    Subject: $"ai:{verb}",
                    Summary: $"{record.Verb} has no source: {record.Why}",
                    ReasonCode: record.Reason,
                    Correction: record.Correction,
                    Source: "Sylin.Koan.AI",
                    CorrelationId: code));
            }
        }

        var elected = records.Where(static record => record.Source is not null).ToArray();
        if (elected.Length == 0)
        {
            KoanLog.BootInfo(_logger, "ai.election", "none",
                ("sources", string.Join(", ", candidates.Select(static c => $"{c.Provider.Id}={(c.Usable ? "usable" : "unusable")}"))));
            return;
        }

        KoanLog.BootInfo(_logger, "ai.election", string.Join(", ", elected.Select(static r => $"{r.Verb}={r.Source}")),
            elected.Select(static r => ((string Key, object? Value))(r.Verb.ToString().ToLowerInvariant(), $"{r.Source} ({r.Reason})"))
                .ToArray());
    }

    private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    // ---- steps --------------------------------------------------------------------------------------------------

    /// <summary>Reads the catalog at validate (T3). A default model an authoritative catalog does not list degrades the
    /// node, unless the source manages its models, whose provision step installs it; a listing that fails degrades the
    /// node too, and first use reads again.</summary>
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
                if (!snapshot.Authoritative || provider.ModelManager is not null) return StepVerdict.Fine;
                var missing = MissingDefaults(provider, snapshot);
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

    // The default models an authoritative snapshot does not list.
    private static string[] MissingDefaults(IAiProvider provider, AiModelSnapshot snapshot)
        => provider.Ai.DefaultModels.Values
            .Where(static model => !string.IsNullOrWhiteSpace(model))
            .Where(model => snapshot.Find(model) is null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    /// <summary>
    /// Installs a default model the validated catalog does not list (Ai§7 Provision), for a source that manages its
    /// models (<see cref="IAiModelManager"/>), when core's <see cref="ProvisioningGate"/> allows it, then reads the catalog
    /// again. A refusal by the gate, or an install that fails, leaves the node degraded and serving, saying so.
    /// </summary>
    private sealed class ProvisionStep(IAiProvider provider, IAiModelManager manager, AiModelCatalog catalog, AdapterGraph graph)
        : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Provision;
        public int Order => 0;
        public string Id => "ai.provision";

        public async ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
        {
            if (catalog.Last is not { Authoritative: true } seen) return StepVerdict.Fine;
            var missing = MissingDefaults(provider, seen);
            if (missing.Length == 0) return StepVerdict.Fine;

            var named = $"default model{(missing.Length == 1 ? "" : "s")} '{string.Join("', '", missing)}'";
            if (!ProvisioningGate.Allows(graph, consent: false))
            {
                return StepVerdict.Degraded(AdapterReason.MissingDependency,
                    $"{provider.Name} does not list its {named}, and this host may not install it.",
                    $"Load the model on the server, or set the default model to one it lists. {ProvisioningGate.Refusal}");
            }

            foreach (var model in missing)
            {
                string? failure;
                try
                {
                    var result = await manager.EnsureInstalled(new() { Model = model }, ct).ConfigureAwait(false);
                    failure = result.Success ? null : result.Message ?? "the server refused";
                }
                catch (Exception error) when (!ct.IsCancellationRequested)
                {
                    failure = error.Message;
                }

                if (failure is not null)
                {
                    return StepVerdict.Degraded(AdapterReason.MissingDependency,
                        $"{provider.Name} could not install its default model '{model}': {failure}",
                        "Load the model on the server, or set the default model to one it lists.");
                }
            }

            try
            {
                await catalog.Refresh(seen, ct).ConfigureAwait(false);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // Installed; the listing that would show it failed, and the next read lists it.
            }

            return StepVerdict.FineWith($"{provider.Name} installed its {named}.");
        }
    }

    /// <summary>A source that cannot serve until its configuration changes (the environment gate, an unsatisfied
    /// placement, a claimed name, a route the adapter could not resolve, a leftover named source, or not usable and not
    /// elected): the node's verdict, with compose's reason.</summary>
    private sealed class Verdict(string id, AdapterReason reason, string message, string correction) : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Validate;
        public int Order => 0;
        public string Id => id;

        public ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
            => ValueTask.FromResult(StepVerdict.CouldNot(reason, message, correction, untilChanged: true));
    }

    private sealed record Candidate(
        IAiProvider Provider,
        bool Usable,
        IReadOnlyList<string> Routes,
        string? Detail,
        string? Correction,
        Verdict? Refusal = null,
        bool SignedOut = false);

    private sealed record Choice(string? Provider, string Key, string? Why, string? Correction);
}
