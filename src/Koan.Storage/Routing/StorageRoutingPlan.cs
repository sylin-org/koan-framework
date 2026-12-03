using Koan.Core.Nodes;
using Koan.Core.Composition;
using Koan.Core.Providers;
using Koan.Storage.Abstractions;
using Koan.Storage.Infrastructure;
using Koan.Storage.Options;
using Koan.Storage.Replication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Storage.Routing;

/// <summary>Immutable profile routes compiled once for one host.</summary>
internal sealed class StorageRoutingPlan
{
    private readonly IReadOnlyDictionary<string, StorageRoute> _routes;

    public StorageRoutingPlan(
        IOptions<StorageOptions> options,
        StorageProviderCatalog providers,
        ILogger<StorageRoutingPlan> logger,
        KoanApplicationReferenceManifest? references = null,
        AdapterGraph? graph = null,
        Catalogue.StorageCatalogue? catalogue = null)
        : this(options, providers, logger, references, allowImplicitLocalDefault: true, graph, catalogue)
    {
    }

    internal StorageRoutingPlan(
        IOptions<StorageOptions> options,
        StorageProviderCatalog providers,
        ILogger<StorageRoutingPlan> logger,
        KoanApplicationReferenceManifest? references,
        bool allowImplicitLocalDefault,
        AdapterGraph? graph = null,
        Catalogue.StorageCatalogue? catalogue = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(logger);

        var configured = options.Value;
        var nodes = graph is null ? null : new StorageNodes(graph, catalogue);
        if (graph is not null && catalogue is not null) graph.Declare(Catalogue.StorageCatalogue.Node);
        Nodes = nodes;
        var routes = new Dictionary<string, StorageRoute>(StringComparer.OrdinalIgnoreCase);
        if (configured.Profiles is null || configured.Profiles.Count == 0)
        {
            if (!string.IsNullOrWhiteSpace(configured.Provider))
            {
                var exact = providers.Find(configured.Provider)
                    ?? throw MissingProvider(StorageConstants.DefaultProfile, configured.Provider, providers.Candidates);

                routes.Add(
                    StorageConstants.DefaultProfile,
                    Route(
                        StorageConstants.DefaultProfile,
                        StorageConstants.DefaultProfile,
                        exact,
                        ProviderIntentPosture.Required,
                        "explicit-provider"));
                DefaultProfile = StorageConstants.DefaultProfile;
            }
            else
            {
                if (!TrySynthesizeDefaultLocalProfile(
                        configured,
                        providers,
                        references,
                        allowImplicitLocalDefault,
                        out var defaultLocal))
                {
                    throw new InvalidOperationException(
                        "Koan Storage has no profiles. Configure at least one Koan:Storage:Profiles entry with a container.");
                }

                routes.Add(
                    StorageConstants.DefaultProfile,
                    Route(
                        StorageConstants.DefaultProfile,
                        StorageConstants.DefaultProfile,
                        defaultLocal!,
                        ProviderIntentPosture.Automatic,
                        "implicit-local-default",
                        directIntent: references?.IsPresent == true));
                DefaultProfile = StorageConstants.DefaultProfile;
            }
        }
        else
        {
            foreach (var (name, profile) in configured.Profiles.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(name))
                    throw new InvalidOperationException("Koan Storage profile names cannot be empty.");
                if (string.IsNullOrWhiteSpace(profile.Container))
                    throw new InvalidOperationException($"Koan Storage profile '{name}' has no container.");

                routes.Add(name, CompileRoute(name, profile, providers, logger, nodes));
            }

            if (!string.IsNullOrWhiteSpace(configured.DefaultProfile))
            {
                if (!routes.ContainsKey(configured.DefaultProfile))
                {
                    throw new InvalidOperationException(
                        $"Koan Storage DefaultProfile '{configured.DefaultProfile}' does not exist. " +
                        $"Choose one of: {string.Join(", ", routes.Keys.Order(StringComparer.Ordinal))}.");
                }

                DefaultProfile = configured.DefaultProfile;
            }
            else if (routes.Count == 1)
            {
                DefaultProfile = routes.Keys.Single();
            }
        }

        if (nodes is not null)
        {
            foreach (var route in routes.Values.ToArray())
            {
                if (route.Provider.Placement != StorageProviderPlacement.Composite)
                    routes[route.Name] = route with { Node = nodes.Elect(route.Provider) };
            }
        }

        _routes = routes;
        Routes = routes.Values.OrderBy(static route => route.Name, StringComparer.Ordinal).ToArray();
    }

    internal static bool CanSynthesizeDefaultLocalProfile(
        StorageOptions options,
        StorageProviderCatalog providers,
        KoanApplicationReferenceManifest? references,
        bool allowImplicitLocalDefault = true)
        => TrySynthesizeDefaultLocalProfile(options, providers, references, allowImplicitLocalDefault, out _);

    private static bool TrySynthesizeDefaultLocalProfile(
        StorageOptions options,
        StorageProviderCatalog providers,
        KoanApplicationReferenceManifest? references,
        bool allowImplicitLocalDefault,
        out StorageProviderCandidate? defaultLocal)
    {
        defaultLocal = null;
        if (!allowImplicitLocalDefault) return false;
        if ((options.Profiles?.Count ?? 0) > 0
            || !string.IsNullOrWhiteSpace(options.DefaultProfile)
            || !string.IsNullOrWhiteSpace(options.Provider))
            return false;

        var candidate = providers.Best(StorageProviderPlacement.Local);
        if (candidate is not null)
        {
            if (IsDirectOrApplicationSupplied(candidate, providers, references))
            {
                defaultLocal = candidate;
                return true;
            }

            return false;
        }

        var nonComposite = providers.Candidates
            .Where(static item => item.Placement != StorageProviderPlacement.Composite)
            .ToArray();
        if (nonComposite.Length == 1)
        {
            var single = nonComposite[0];
            if (IsDirectOrApplicationSupplied(single, providers, references))
            {
                defaultLocal = single;
                return true;
            }
        }

        return false;
    }

    private static bool IsDirectOrApplicationSupplied(
        StorageProviderCandidate candidate,
        StorageProviderCatalog providers,
        KoanApplicationReferenceManifest? references)
    {
        if (references is null || providers.IsDirect(candidate, references))
            return true;

        if (references.IsPresent)
            return false;

        var ns = candidate.Provider.GetType().Namespace ?? string.Empty;
        return !ns.StartsWith("Koan.Storage.Connector.", StringComparison.Ordinal);
    }

    public string? DefaultProfile { get; }

    /// <summary>The elected stores' nodes, and provisioning step P1; none on a plan composed without the graph.</summary>
    internal StorageNodes? Nodes { get; }
    public IReadOnlyList<StorageRoute> Routes { get; }

    public (StorageRoute Route, string Container) Resolve(string? profile, string? container)
    {
        var profileName = string.IsNullOrWhiteSpace(profile) ? DefaultProfile : profile;
        if (string.IsNullOrWhiteSpace(profileName))
        {
            throw new InvalidOperationException(
                "Koan Storage cannot infer a profile because several profiles are configured. " +
                "Set Koan:Storage:DefaultProfile or pass an explicit profile.");
        }

        if (!_routes.TryGetValue(profileName, out var route))
        {
            throw new InvalidOperationException(
                $"Unknown Koan Storage profile '{profileName}'. Available profiles: " +
                $"{string.Join(", ", _routes.Keys.Order(StringComparer.Ordinal))}.");
        }

        return (route, string.IsNullOrWhiteSpace(container) ? route.Container : container);
    }

    private static StorageRoute CompileRoute(
        string name,
        StorageOptions.StorageProfile profile,
        StorageProviderCatalog providers,
        ILogger logger,
        StorageNodes? nodes)
    {
        if (!string.IsNullOrWhiteSpace(profile.Provider))
        {
            var exact = providers.Find(profile.Provider)
                ?? throw MissingProvider(name, profile.Provider, providers.Candidates);

            if (profile.Mode is StorageMode.Local or StorageMode.Remote)
            {
                var requiredPlacement = profile.Mode == StorageMode.Local
                    ? StorageProviderPlacement.Local
                    : StorageProviderPlacement.Remote;
                if (exact.Placement != requiredPlacement)
                {
                    throw new InvalidOperationException(
                        $"Koan Storage profile '{name}' pins provider '{exact.Id}' ({exact.Placement}) but requires " +
                        $"{requiredPlacement} mode. Correct the provider or remove the contradictory mode.");
                }
            }

            if (profile.Mode != StorageMode.Replicated)
                return Route(name, profile.Container, exact, ProviderIntentPosture.Required, "explicit-provider");

            if (exact.Placement == StorageProviderPlacement.Composite)
                return Route(name, profile.Container, exact, ProviderIntentPosture.Required, "explicit-composite");

            return ComposeReplicated(name, profile, exact, providers, logger, nodes, explicitProvider: true);
        }

        return profile.Mode switch
        {
            StorageMode.Local => RequirePlacement(name, profile.Container, providers, StorageProviderPlacement.Local),
            StorageMode.Remote => RequirePlacement(name, profile.Container, providers, StorageProviderPlacement.Remote),
            StorageMode.Replicated => ComposeReplicated(name, profile, null, providers, logger, nodes, explicitProvider: false),
            null => Automatic(name, profile, providers, logger, nodes),
            _ => throw new InvalidOperationException(
                $"Koan Storage profile '{name}' has unsupported mode value '{profile.Mode}'.")
        };
    }

    private static StorageRoute Automatic(
        string name,
        StorageOptions.StorageProfile profile,
        StorageProviderCatalog providers,
        ILogger logger,
        StorageNodes? nodes)
    {
        var local = providers.Best(StorageProviderPlacement.Local);
        var remote = providers.Best(StorageProviderPlacement.Remote);
        if (local is not null && remote is not null)
            return Compose(
                name,
                profile,
                local,
                remote,
                logger,
                nodes,
                ProviderIntentPosture.Automatic,
                "automatic-replicated");
        if (local is not null)
            return Route(name, profile.Container, local, ProviderIntentPosture.Automatic, "automatic-local");
        if (remote is not null)
            return Route(name, profile.Container, remote, ProviderIntentPosture.Automatic, "automatic-remote");

        throw new InvalidOperationException(
            $"Koan Storage profile '{name}' has no provider pin and no Local or Remote provider is referenced. " +
            "Reference a Storage connector or configure an exact Provider.");
    }

    private static StorageRoute RequirePlacement(
        string name,
        string container,
        StorageProviderCatalog providers,
        StorageProviderPlacement placement)
    {
        var selected = providers.Best(placement)
            ?? throw new InvalidOperationException(
                $"Koan Storage profile '{name}' requires {placement} mode, but no {placement} provider is referenced.");
        return Route(name, container, selected, ProviderIntentPosture.Required, $"required-{placement.ToString().ToLowerInvariant()}");
    }

    private static StorageRoute ComposeReplicated(
        string name,
        StorageOptions.StorageProfile profile,
        StorageProviderCandidate? exact,
        StorageProviderCatalog providers,
        ILogger logger,
        StorageNodes? nodes,
        bool explicitProvider)
    {
        var local = exact?.Placement == StorageProviderPlacement.Local
            ? exact
            : providers.Best(StorageProviderPlacement.Local);
        var remote = exact?.Placement == StorageProviderPlacement.Remote
            ? exact
            : providers.Best(StorageProviderPlacement.Remote);

        if (local is null || remote is null)
        {
            var missing = local is null ? "Local" : "Remote";
            throw new InvalidOperationException(
                $"Koan Storage profile '{name}' requires Replicated mode, but no {missing} provider is referenced. " +
                "Reference both placements or choose Local/Remote mode; Koan will not weaken replication intent.");
        }

        return Compose(
            name,
            profile,
            local,
            remote,
            logger,
            nodes,
            ProviderIntentPosture.Required,
            explicitProvider ? "explicit-replicated" : "required-replicated");
    }

    private static StorageRoute Compose(
        string name,
        StorageOptions.StorageProfile profile,
        StorageProviderCandidate local,
        StorageProviderCandidate remote,
        ILogger logger,
        StorageNodes? nodes,
        ProviderIntentPosture posture,
        string reason)
    {
        nodes?.Elect(local.Provider);
        nodes?.Elect(remote.Provider);
        var provider = new ReplicatedStorageProvider(
            local.Provider,
            remote.Provider,
            name,
            profile.LocalCache,
            nodes?.Graph,
            logger,
            nodes is null ? null : Provisioner(nodes));
        return new StorageRoute(
            name,
            profile.Container,
            provider,
            Koan.Core.Capabilities.CapabilityBinding.Of(provider),
            new ProviderSelectionReceipt(
                $"storage:profile:{name}",
                provider.Name,
                posture,
                Math.Max(local.Priority, remote.Priority),
                reason))
        {
            Node = nodes?.Elect(provider)
        };
    }

    private static StorageRoute Route(
        string name,
        string container,
        StorageProviderCandidate provider,
        ProviderIntentPosture posture,
        string reason,
        bool directIntent = false)
        => new(
            name,
            container,
            provider.Provider,
            provider.Binding,
            new ProviderSelectionReceipt(
                $"storage:profile:{name}",
                provider.Id,
                posture,
                provider.Priority,
                reason,
                directIntent));

    // A replicated route's tiers are elected too: each is required, and P1 runs on the tier it writes to.
    private static Func<IBlobStore, ContainerName, CancellationToken, ValueTask> Provisioner(StorageNodes nodes)
        => (store, container, ct) => nodes.Provision(nodes.Elect(store), container, ct);

    private static InvalidOperationException MissingProvider(
        string profile,
        string provider,
        IReadOnlyList<StorageProviderCandidate> candidates)
        => new(
            $"Koan Storage profile '{profile}' references unknown provider '{provider}'. " +
            $"Referenced providers: {(candidates.Count == 0 ? "none" : string.Join(", ", candidates.Select(static candidate => candidate.Id)))}. " +
            "Correct the provider name or reference its connector.");
}

internal sealed record StorageRoute(
    string Name,
    string Container,
    IBlobStore Provider,
    Koan.Core.Capabilities.CapabilityBinding Binding,
    ProviderSelectionReceipt Receipt)
{
    /// <summary>The elected store's node; for a replicated route, its own node over its two tiers' nodes.</summary>
    public Koan.Core.Nodes.AdapterNode? Node { get; init; }
}
