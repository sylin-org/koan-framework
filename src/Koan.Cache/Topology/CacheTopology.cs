using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Abstractions.Stores;
using Koan.Cache.Adapters.Memory;
using Koan.Cache.Options;
using Koan.Core.Capabilities;
using Koan.Core.Providers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Cache.Topology;

/// <summary>One immutable Local/Remote Cache topology compiled for the host.</summary>
internal sealed class CacheTopology
{
    public CacheTopology(
        IEnumerable<ICacheStore> stores,
        IOptions<CacheOptions> options,
        IOptions<MemoryCacheAdapterOptions> memory,
        ILogger<CacheTopology> logger)
    {
        ArgumentNullException.ThrowIfNull(stores);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        var catalog = ProviderCatalog<ICacheStore>.Compile(
            stores,
            static store => new ProviderCandidateDescriptor(
                store.Name,
                priority: ProviderMetadata.Priority(store.GetType())));
        Candidates = catalog.Candidates
            .Select(static candidate => new CacheStoreCandidate(
                candidate.Value,
                candidate.Id,
                candidate.Value.Placement,
                candidate.Priority,
                CapabilityBinding.Of(candidate.Value)))
            .ToArray();
        TagIndexCapacity = memory.Value.TagIndexCapacity;

        var localPin = options.Value.LocalProvider;
        var remotePin = options.Value.RemoteProvider;
        var generalPin = options.Value.Provider;
        if (!string.IsNullOrWhiteSpace(generalPin)
            && (string.IsNullOrWhiteSpace(localPin) || string.IsNullOrWhiteSpace(remotePin)))
        {
            var matched = Pinned(catalog, generalPin, placement: null);
            if (matched?.Placement == CacheStorePlacement.Local && string.IsNullOrWhiteSpace(localPin))
            {
                localPin = generalPin;
            }
            else if (matched?.Placement == CacheStorePlacement.Remote && string.IsNullOrWhiteSpace(remotePin))
            {
                remotePin = generalPin;
            }
        }

        LocalRoute = Select(catalog, CacheStorePlacement.Local, localPin);
        RemoteRoute = Select(catalog, CacheStorePlacement.Remote, remotePin);

        if (IsLayered)
            logger.LogInformation("Koan.Cache topology: layered (L1={Local}, L2={Remote}).", Local!.Name, Remote!.Name);
        else if (IsLocalOnly)
            logger.LogInformation("Koan.Cache topology: local-only (L1={Local}).", Local!.Name);
        else if (IsRemoteOnly)
            logger.LogInformation("Koan.Cache topology: remote-only (L2={Remote}).", Remote!.Name);
        else
            logger.LogWarning("Koan.Cache topology has no eligible store.");
    }

    /// <summary>
    /// What is wrong with the host's provider pins, or null. A pin that names no registered store, or a store of the
    /// other placement, elects nothing for its tier: the <c>cache</c> node is then unavailable with this reason until the
    /// configuration changes, and first use throws it. Koan does not weaken an explicit pin.
    /// </summary>
    public (string Message, string Correction)? Misconfiguration { get; private set; }

    public IReadOnlyList<CacheStoreCandidate> Candidates { get; }

    /// <summary>The cache family's capability interfaces a store may implement.</summary>
    private static readonly Type[] Capabilities = [typeof(ITagIndex)];

    /// <summary>The names of the capabilities <paramref name="binding"/> has, for facts.</summary>
    public static IEnumerable<string> CapabilitiesOf(CapabilityBinding binding)
        => Capabilities.Where(binding.Has).Select(static capability => capability.Name);

    /// <summary>How many tags the layer's in-process tag index holds for a store without its own.</summary>
    public int TagIndexCapacity { get; }
    public CacheStoreRoute? LocalRoute { get; }
    public CacheStoreRoute? RemoteRoute { get; }
    public ICacheStore? Local => LocalRoute?.Store;
    public ICacheStore? Remote => RemoteRoute?.Store;
    public ProviderSelectionReceipt? LocalReceipt => LocalRoute?.Receipt;
    public ProviderSelectionReceipt? RemoteReceipt => RemoteRoute?.Receipt;
    public bool HasAny => LocalRoute is not null || RemoteRoute is not null;
    public bool IsLayered => LocalRoute is not null && RemoteRoute is not null;
    public bool IsLocalOnly => LocalRoute is not null && RemoteRoute is null;
    public bool IsRemoteOnly => LocalRoute is null && RemoteRoute is not null;

    public void Require(CacheTier tier, string operation)
    {
        var available = tier switch
        {
            CacheTier.LocalOnly => LocalRoute is not null,
            CacheTier.RemoteOnly => RemoteRoute is not null,
            CacheTier.Layered => HasAny,
            _ => false
        };
        if (available) return;

        var correction = tier == CacheTier.LocalOnly
            ? "Reference a Local Cache adapter or choose Layered/RemoteOnly."
            : tier == CacheTier.RemoteOnly
                ? "Reference a Remote Cache adapter or choose Layered/LocalOnly."
                : "Reference a Cache store provider.";
        throw new InvalidOperationException(
            $"Koan Cache cannot perform {operation} with tier '{tier}' because that tier is unavailable. {correction}");
    }

    private CacheStoreRoute? Select(
        ProviderCatalog<ICacheStore> catalog,
        CacheStorePlacement placement,
        string? pinnedName)
    {
        var candidates = catalog.Candidates
            .Where(candidate => candidate.Value.Placement == placement)
            .ToArray();

        ProviderCandidate<ICacheStore>? selected;
        ProviderIntentPosture posture;
        string reason;
        if (!string.IsNullOrWhiteSpace(pinnedName))
        {
            if (Pinned(catalog, pinnedName, placement) is not { } pinned) return null;
            selected = catalog.Describe(pinned);
            posture = ProviderIntentPosture.Required;
            reason = "explicit-binding";
        }
        else
        {
            var store = catalog.Best(candidates, static (left, right) => right.Priority.CompareTo(left.Priority));
            if (store is null) return null;
            selected = catalog.Describe(store);
            posture = ProviderIntentPosture.Automatic;
            reason = "priority-selection";
        }

        var compiled = Candidates.Single(candidate => ReferenceEquals(candidate.Store, selected.Value));
        return new CacheStoreRoute(
            compiled.Store,
            compiled.Binding,
            new ProviderSelectionReceipt(
                placement == CacheStorePlacement.Local ? "cache:local" : "cache:remote",
                compiled.Id,
                posture,
                compiled.Priority,
                reason));
    }

    // The one pin resolution (RC4): the store a pin names, or null with the misconfiguration recorded.
    private ICacheStore? Pinned(ProviderCatalog<ICacheStore> catalog, string pin, CacheStorePlacement? placement)
    {
        var found = catalog.Find(pin);
        if (found is null)
        {
            var choices = catalog.Candidates
                .Where(candidate => placement is null || candidate.Value.Placement == placement)
                .Select(static candidate => candidate.Id).ToArray();
            Misconfiguration ??= (
                $"The cache provider pin '{pin}' names no registered store. " +
                $"Candidates: {(choices.Length == 0 ? "none" : string.Join(", ", choices))}.",
                "Correct the provider name, or reference the intended adapter.");
            return null;
        }

        if (placement is { } wanted && found.Placement != wanted)
        {
            Misconfiguration ??= (
                $"The cache provider '{catalog.Describe(found).Id}' is {found.Placement}, so it cannot satisfy the {wanted} pin.",
                $"Pin a {wanted} store, or move the pin to {found.Placement}Provider.");
            return null;
        }

        return found;
    }
}

internal sealed record CacheStoreCandidate(
    ICacheStore Store,
    string Id,
    CacheStorePlacement Placement,
    int Priority,
    CapabilityBinding Binding);

internal sealed record CacheStoreRoute(
    ICacheStore Store,
    CapabilityBinding Binding,
    ProviderSelectionReceipt Receipt);
