using Koan.AI.Contracts.Adapters;

namespace Koan.AI.Contracts.Routing;

public interface IAiAdapterRegistry
{
    IReadOnlyList<IAiProvider> All { get; }
    IAiProvider? Get(string id);
}
