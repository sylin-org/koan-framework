namespace Koan.AI.Contracts.Sources;

/// <summary>
/// Runtime discovery state for an AI endpoint registered during host startup.
/// </summary>
public enum AiEndpointState
{
    Functional,
    Unauthenticated,
    Unavailable
}

/// <summary>
/// Descriptor published by a provider activator describing a discovered Cloud, Local, or CLI AI endpoint.
/// </summary>
public sealed record AiEndpointDescriptor(
    string Id,
    string Name,
    string ProviderFamily,
    string Transport,
    AiEndpointState State,
    string? Version,
    IReadOnlyCollection<string> Capabilities,
    int BaselinePriority,
    string? SetupHint = null,
    string? Detail = null);

/// <summary>
/// Singleton catalog of all discovered AI endpoints (functional, unauthenticated, or unavailable)
/// and live user-selected routing preferences.
/// </summary>
public interface IAiEndpointCatalog
{
    void Register(AiEndpointDescriptor descriptor);

    IReadOnlyCollection<AiEndpointDescriptor> GetAll();

    AiEndpointDescriptor? Get(string id);

    bool TryGet(string id, out AiEndpointDescriptor? descriptor);

    string? SelectedSourceId { get; }

    IReadOnlyDictionary<string, string> SelectedSourcesByCapability { get; }

    string? GetSelectedSource(string? capability = null);

    void SetSelectedSource(string? sourceId, string? capability = null);

    void ClearSelections();
}
