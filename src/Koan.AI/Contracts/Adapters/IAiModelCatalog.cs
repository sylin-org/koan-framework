using Koan.AI.Contracts.Models;

namespace Koan.AI.Contracts.Adapters;

/// <summary>
/// A provider with a model route (Ai§4, a mechanism): its list is complete, so the layer's catalog is authoritative.
/// The layer lists once per source and serves the snapshot (<see cref="Koan.AI.Catalog.AiModelCatalog"/>); a
/// provider without a route is catalogued from its profile's default models.
/// </summary>
public interface IAiModelCatalog : IAiProvider
{
    /// <summary>The models the provider serves, each with its limits when the provider states them.</summary>
    Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default);
}
