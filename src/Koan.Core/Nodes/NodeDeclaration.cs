using Koan.Core.Routes;

namespace Koan.Core.Nodes;

/// <summary>
/// What an owner says about one provider source, so that the graph can compose, run and report it (core layer 5.2).
/// Register one with <c>services.AddSingleton(sp =&gt; new NodeDeclaration(...))</c>, or hand it to
/// <see cref="AdapterGraph.Declare"/> from the owner.
/// </summary>
/// <param name="Id">The node's id, unique in the host (<c>ai:lmstudio</c>, <c>data:main</c>).</param>
/// <param name="Family">The family that owns it (<c>data</c>, <c>ai</c>, <c>storage</c>).</param>
public sealed record NodeDeclaration(string Id, string Family)
{
    /// <summary>Whether host readiness counts it: the pillar elected it. A node a required node depends on is
    /// required too.</summary>
    public bool Required { get; init; }

    /// <summary>The provider identifier this node represents for <c>Koan:Providers</c> election (e.g. <c>redis</c>,
    /// <c>inmemory</c>, <c>json</c>), or null when election does not apply to it directly.</summary>
    public string? Provider { get; init; }

    /// <summary>Optional aliases that also elect <see cref="Provider"/> (e.g. <c>memory</c> for <c>inmemory</c>).</summary>
    public IReadOnlyList<string> ProviderAliases { get; init; } = [];

    /// <summary>The pillar this node belongs to (e.g. <c>Data</c>), or null when it is shared across pillars and
    /// becomes required whenever any pillar elects its <see cref="Provider"/>.</summary>
    public string? Pillar { get; init; }

    /// <summary>Optional sub-key within <see cref="Pillar"/> (e.g. a Data source name such as <c>Default</c> or
    /// <c>Archive</c>).</summary>
    public string? ElectionKey { get; init; }

    /// <summary>The configured route: an address, a connection string or a path; <c>auto</c> to discover it at
    /// reach; null when none is configured. Ignored when the owner has no probe.</summary>
    public string? Route { get; init; }

    /// <summary>
    /// The routes of a source with several servers, in the order a call tries them; empty by default. A declaration
    /// names <see cref="Route"/> or <see cref="Routes"/>, never both (both is the node's misconfigured verdict). One route
    /// here is the same as <see cref="Route"/>. With more, the first is the node's own route (what its client, discovery
    /// and <see cref="AdapterNode.Route"/> see); reach takes one child per route, keyed by the route, in this order,
    /// reaches each, and the node serves while any of them does.
    /// </summary>
    public IReadOnlyList<string> Routes { get; init; } = [];

    /// <summary>The service name discovery knows the route by, when <see cref="Route"/> is <c>auto</c>.</summary>
    public string? DiscoveryService { get; init; }

    /// <summary>What the owner declares about itself: the timeout and the credential it expects.</summary>
    public AdapterProfile Profile { get; init; } = new();

    /// <summary>The adapter that owns the node. Compose binds its capabilities once: its <see cref="IAdapterProbe"/>, when
    /// it implements one, is the node's probe (none: nothing to reach, and reach is skipped), and a capability dependency
    /// is answered by that binding. Null when the node has no adapter of its own.</summary>
    public object? Owner { get; init; }

    /// <summary>What it needs.</summary>
    public IReadOnlyList<NodeDependency> Dependencies { get; init; } = [];

    /// <summary>The steps the owner's layers contribute.</summary>
    public IReadOnlyList<IInitializationStep> Steps { get; init; } = [];

    /// <summary>How many child nodes it keeps before the least recently used is evicted.</summary>
    public int ChildCapacity { get; init; } = 256;
}
