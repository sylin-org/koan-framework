using Koan.Core.Capabilities;
using Koan.Core.Composition;
using Koan.Core.Providers;
using Koan.Storage.Abstractions;

namespace Koan.Storage.Routing;

/// <summary>Host-owned Storage provider identities, capability bindings, placement, and deterministic rank.</summary>
internal sealed class StorageProviderCatalog
{
    private readonly ProviderCatalog<IBlobStore> _providers;
    private readonly IReadOnlyDictionary<IBlobStore, StorageProviderCandidate> _descriptions;

    public StorageProviderCatalog(IEnumerable<IBlobStore> providers)
    {
        _providers = ProviderCatalog<IBlobStore>.Compile(providers, DescribeProvider);
        var descriptions = new Dictionary<IBlobStore, StorageProviderCandidate>(ReferenceEqualityComparer.Instance);
        foreach (var candidate in _providers.Candidates)
            descriptions.Add(candidate.Value, CompileCandidate(candidate));
        _descriptions = descriptions;
        Candidates = _providers.Candidates.Select(candidate => _descriptions[candidate.Value]).ToArray();
    }

    public IReadOnlyList<StorageProviderCandidate> Candidates { get; }

    public StorageProviderCandidate? Find(string? identity)
    {
        var provider = _providers.Find(identity);
        return provider is null ? null : _descriptions[provider];
    }

    public StorageProviderCandidate? Best(StorageProviderPlacement placement)
    {
        var provider = _providers.Best(
            _providers.Candidates.Where(candidate => candidate.Value.Placement == placement),
            static (left, right) => right.Priority.CompareTo(left.Priority));
        return provider is null ? null : _descriptions[provider];
    }

    public bool IsDirect(StorageProviderCandidate candidate, KoanApplicationReferenceManifest references)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(references);
        if (!references.IsPresent) return false;
        return _providers.Direct(references).Any(provider => ReferenceEquals(provider, candidate.Provider));
    }

    private static ProviderCandidateDescriptor DescribeProvider(IBlobStore provider)
        => new(
            provider.Name,
            referenceIdentities: ProviderMetadata.References(provider.GetType()),
            priority: ProviderMetadata.Priority(provider.GetType()));

    private static StorageProviderCandidate CompileCandidate(ProviderCandidate<IBlobStore> candidate)
        => new(
            candidate.Value,
            candidate.Id,
            candidate.Value.Placement,
            candidate.Priority,
            CapabilityBinding.Of(candidate.Value));
}

internal sealed record StorageProviderCandidate(
    IBlobStore Provider,
    string Id,
    StorageProviderPlacement Placement,
    int Priority,
    CapabilityBinding Binding);
