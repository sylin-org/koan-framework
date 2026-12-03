using Koan.AI.Usage;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.Core.Capabilities;
using Koan.Core.Nodes;

namespace Koan.AI.Catalog;

/// <summary>
/// What the AI layer keeps on a source's node (Ai§8): the adapter and its profile, the node's capability binding, the
/// source's model catalog and its concurrency gate. The compose step attaches it once; the slots of a graph are the
/// only registry of sources, and everything that answers a question about a source reads it here. Which verbs a source
/// serves is the election record's (<see cref="Koan.AI.Routing.AiElection"/>); whether it may serve is its node's.
/// </summary>
public sealed class AiSourceSlot
{
    private AiSourceSlot(AdapterNode node, IAiProvider provider, AiModelCatalog catalog)
    {
        Concurrency = AiProviderGate.For(provider.Ai.MaxConcurrent);
        Node = node;
        Provider = provider;
        Catalog = catalog;
    }

    /// <summary>The source's node.</summary>
    public AdapterNode Node { get; }

    /// <summary>The adapter.</summary>
    public IAiProvider Provider { get; }

    /// <summary>The adapter's AI profile.</summary>
    public AiProfile Profile => Provider.Ai;

    /// <summary>The adapter's capabilities, as the node bound them.</summary>
    public CapabilityBinding Binding => Node.Capabilities;

    /// <summary>The source's model catalog: read at validate, then served from its snapshot.</summary>
    public AiModelCatalog Catalog { get; }

    /// <summary>The source's concurrency gate, from <see cref="AiProfile.MaxConcurrent"/> (Ai§5 T5).</summary>
    public AiProviderGate Concurrency { get; }

    /// <summary>
    /// The server a call to this source goes to; its route is the node's <see cref="AdapterNode.Route"/>. A source with
    /// one route is its node. A source with several is the first of its route children, in declared order, that serves;
    /// when none does, the first, so a call fails with that route's reason. One rule, no policy.
    /// </summary>
    public AdapterNode Serving()
    {
        var routes = Node.Declaration.Routes;
        if (routes.Count <= 1) return Node;
        foreach (var route in routes)
        {
            var child = Node.RouteChild(route);
            if (child.Status.Serves) return child;
        }

        return Node.RouteChild(routes[0]);
    }

    /// <summary>The id of the node of the source named <paramref name="provider"/>: <c>ai:&lt;provider&gt;</c>.</summary>
    public static string NodeId(string provider) => $"ai:{provider}";

    /// <summary>The slot of the source named <paramref name="provider"/> in <paramref name="graph"/>, or null when the
    /// host composed no such source.</summary>
    public static AiSourceSlot? Of(AdapterGraph graph, string provider)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        return graph.TryGetNode(NodeId(provider), out var node) ? Of(node) : null;
    }

    /// <summary>Every source <paramref name="graph"/> composed: each node with an attached slot, by id.</summary>
    public static IReadOnlyList<AiSourceSlot> All(AdapterGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        return graph.Nodes
            .Select(Of)
            .OfType<AiSourceSlot>()
            .OrderBy(static slot => slot.Provider.Id, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>The slot on <paramref name="node"/>, or null when the AI layer attached none.</summary>
    public static AiSourceSlot? Of(AdapterNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Slot<Holder>(static _ => new Holder()).Value;
    }

    internal static AiSourceSlot Attach(AdapterNode node, IAiProvider provider, AiModelCatalog catalog)
    {
        var holder = node.Slot<Holder>(static _ => new Holder());
        lock (holder) return holder.Value ??= new AiSourceSlot(node, provider, catalog);
    }

    // The node's slot is created on first ask; a reader that asks before compose attaches finds it empty.
    private sealed class Holder
    {
        public AiSourceSlot? Value;
    }
}
