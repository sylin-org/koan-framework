using Koan.AI.Catalog;
using Koan.AI.Contracts.Adapters;
using Koan.Core.Nodes;

namespace Koan.AI.Connector.OpenAI.Tests.Support;

/// <summary>
/// An adapter with its node up on a bare graph: the client the graph binds to the adapter's route and key, as every
/// layer call finds it, without a host. Disposing it disposes the graph, and with it the client.
/// </summary>
internal sealed class WireNode<T>(AdapterGraph graph, T adapter) : IDisposable
    where T : IAiProvider
{
    public T Adapter => adapter;

    public void Dispose() => graph.Dispose();
}

internal static class WireNode
{
    /// <summary>Declares the node of the adapter <paramref name="create"/> builds, and waits until it serves.</summary>
    public static async Task<WireNode<T>> Ready<T>(Func<AdapterGraph, T> create, TimeProvider? clock = null)
        where T : IAiProvider
    {
        var graph = new AdapterGraph(clock ?? TimeProvider.System);
        var adapter = create(graph);
        var node = graph.Declare(new NodeDeclaration(AiSourceSlot.NodeId(adapter.Id), "ai")
        {
            Route = adapter.Ai.Routes[0],
            Owner = adapter,
            Profile = adapter.Ai.Node
        });
        await node.Ready(TestContext.Current.CancellationToken);
        return new WireNode<T>(graph, adapter);
    }
}
