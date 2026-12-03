using Koan.AI.Usage;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.Core.Capabilities;
using Koan.Core.Nodes;

namespace Koan.AI.Catalog;

/// <summary>
/// What the AI layer keeps on a source's node (Ai§8): the adapter and its profile, the node's capability binding, the
/// source's model catalog, whether the environment gate let it run, and the verbs it was elected for. The compose step
/// attaches it once; everything that answers a question about a source reads it here.
/// </summary>
public sealed class AiSourceSlot
{
    private AiSourceSlot(AdapterNode node, IAiProvider provider, AiModelCatalog catalog, bool allowed, IReadOnlySet<AiVerb> elected)
    {
        Concurrency = AiProviderGate.For(provider.Ai.MaxConcurrent);
        Node = node;
        Provider = provider;
        Allowed = allowed;
        Elected = elected;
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

    /// <summary>Whether the environment gate in the profile let the source run (always, when it declares none).</summary>
    public bool Allowed { get; }

    /// <summary>The verbs election chose this source for; empty when it was elected for none.</summary>
    public IReadOnlySet<AiVerb> Elected { get; }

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

    /// <summary>The slot on <paramref name="node"/>, or null when the AI layer attached none.</summary>
    public static AiSourceSlot? Of(AdapterNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Slot<Holder>(static _ => new Holder()).Value;
    }

    internal static AiSourceSlot Attach(
        AdapterNode node, IAiProvider provider, AiModelCatalog catalog, bool allowed, IReadOnlySet<AiVerb> elected)
    {
        var holder = node.Slot<Holder>(static _ => new Holder());
        lock (holder) return holder.Value ??= new AiSourceSlot(node, provider, catalog, allowed, elected);
    }

    // The node's slot is created on first ask; a reader that asks before compose attaches finds it empty.
    private sealed class Holder
    {
        public AiSourceSlot? Value;
    }
}
