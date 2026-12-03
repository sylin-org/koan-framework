using Koan.Core.Nodes;

namespace Koan.Storage.Connector.S3.Tests.Conformance;

/// <summary>
/// An S3 store with its node, as the storage layer elects it: every call goes through the node, so a store driven
/// directly needs one. The graph is added to <c>graphs</c>, for the caller to dispose after the store.
/// </summary>
public static class S3Graph
{
    public static S3StorageProvider Bind(S3StorageOptions options, List<AdapterGraph> graphs)
    {
        var graph = new AdapterGraph(TimeProvider.System);
        graphs.Add(graph);
        var provider = new S3StorageProvider(Microsoft.Extensions.Options.Options.Create(options), graph);
        graph.Declare(provider.Node with { Required = true });
        return provider;
    }
}
