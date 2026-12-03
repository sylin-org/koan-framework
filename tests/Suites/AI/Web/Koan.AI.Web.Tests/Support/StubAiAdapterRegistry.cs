using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Routing;

namespace Koan.AI.Web.Tests.Support;

internal sealed class StubAiAdapterRegistry(IReadOnlyList<IAiProvider> adapters) : IAiAdapterRegistry
{
    public IReadOnlyList<IAiProvider> All { get; } = adapters;

    public IAiProvider? Get(string id)
        => All.FirstOrDefault(adapter => string.Equals(adapter.Id, id, StringComparison.OrdinalIgnoreCase));
}
