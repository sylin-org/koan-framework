using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Routing;

namespace Koan.AI.Web.Tests.Support;

internal sealed class StubAiAdapterRegistry(IReadOnlyList<IAiAdapter> adapters) : IAiAdapterRegistry
{
    public IReadOnlyList<IAiAdapter> All { get; } = adapters;

    public IAiAdapter? Get(string id)
        => All.FirstOrDefault(adapter => string.Equals(adapter.Id, id, StringComparison.OrdinalIgnoreCase));
}
