using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Koan.Core.Capabilities;
using Koan.Core.Concurrency;
using Koan.Core.Http;
using Koan.Core.Security;

namespace Koan.Core.Nodes;

/// <summary>
/// One provider source in the host's graph, in any family (core layer 5.2). Only the pipeline moves it between
/// states, and the node stores one value, its own state; <see cref="Status"/> is computed from it when read. A call
/// through the node awaits <see cref="Ready"/>, which reads the own state of the node and of what it stands on,
/// without a lock and without walking its children.
/// </summary>
public sealed class AdapterNode
{
    private readonly AdapterGraph _graph;
    private readonly ConcurrentDictionary<Type, object> _slots = new();
    private readonly BoundedMemo<string, AdapterNode> _children;
    private NodeStatus _own;
    private string? _route;
    private AdapterHttp? _http;
    private ChildHttpCache? _childHttp;
    private Secret? _credential;
    private string? _credentialSource;

    // Pipeline state, read and written by AdapterGraph only. The gate guards _running.
    internal readonly object Gate = new();
    internal Task? Running;
    private NodeDeclaration _declaration;
    internal bool RetryLater;
    internal int Attempts;
    // When the background retry runs it again, in UTC ticks; 0 when none is due.
    internal long RetryAt;
    internal volatile bool IsRequired;
    // The exception the last run's failing step threw, rethrown to first use; null when the run did not fail by one.
    internal ExceptionDispatchInfo? Failure;
    // The client compose built (owned, disposed by the graph) and the route and credential bound into it; the client it
    // replaced stays open until the next change or the graph's disposal, so a call already in flight on it completes.
    internal AdapterHttp? OwnedHttp;
    internal string? HttpRoute;
    internal Secret? HttpCredential;
    internal AdapterHttp? RetiredHttp;
    // When the node was created in its graph: a parent names its first unavailable keyed child in this order.
    internal readonly long Sequence;
    // The children of a node declared with several routes, one slot per route in declared order: the declaration's own
    // fixed set, outside the bounded memo, so the child capacity never evicts them. Null for any other node.
    private readonly AdapterNode?[]? _routes;
    private readonly object _routeGate = new();

    // Whether the node is one of its parent's route children: how its parent reaches, not a node that stands on it.
    internal readonly bool IsRoute;

    internal AdapterNode(AdapterGraph graph, NodeDeclaration declaration, AdapterNode? parent, NodeStatus status,
        bool isRoute = false)
    {
        _graph = graph;
        _declaration = declaration;
        Parent = parent;
        IsRoute = isRoute;
        _own = status;
        _route = declaration.Route ?? (declaration.Routes.Count > 0 ? declaration.Routes[0] : null);
        Sequence = graph.NextSequence();
        if (declaration.Routes.Count > 1) _routes = new AdapterNode?[declaration.Routes.Count];
        IsRequired = declaration.Required;
        _children = new BoundedMemo<string, AdapterNode>(declaration.ChildCapacity, comparer: StringComparer.Ordinal,
            time: graph.Time);
    }

    /// <summary>The node's id, unique in the host; a child's is its parent's id, a slash and its key.</summary>
    public string Id => Declaration.Id;

    /// <summary>The family that owns it.</summary>
    public string Family => Declaration.Family;

    /// <summary>What the owner declared.</summary>
    public NodeDeclaration Declaration => Volatile.Read(ref _declaration);

    internal void UpdateDeclaration(NodeDeclaration declaration) => Volatile.Write(ref _declaration, declaration);

    /// <summary>The node a child belongs to; null for a node of the graph.</summary>
    public AdapterNode? Parent { get; }

    /// <summary>Whether host readiness counts it: declared required, or needed by a required node.</summary>
    public bool Required => IsRequired;

    /// <summary>
    /// The current state, computed when read from the node's own state and what it stands on: a required target (its
    /// parent, a required dependency) that cannot serve makes it unavailable, an optional one degraded; while one or
    /// more children are unavailable, a node that is itself ready shows as degraded, naming them. Only presenting reads
    /// walk the children (at most the child capacity); <see cref="Ready"/> does not.
    /// </summary>
    public NodeStatus Status => _graph.Shown(this);

    /// <summary>The route the node resolved: the configured one, or what discovery accepted at reach.</summary>
    public string? Route => Volatile.Read(ref _route);

    /// <summary>
    /// The owner's capabilities, bound once at compose (core layer 4); <see cref="CapabilityBinding.None"/> for a node
    /// with no owner.
    /// </summary>
    public CapabilityBinding Capabilities { get; internal set; } = CapabilityBinding.None;

    /// <summary>The credential compose resolved; null when none is expected or none was found.</summary>
    public Secret? Credential
    {
        get => Volatile.Read(ref _credential);
        internal set => Volatile.Write(ref _credential, value);
    }

    /// <summary>Where the credential came from, never its value.</summary>
    public string? CredentialSource
    {
        get => Volatile.Read(ref _credentialSource);
        internal set => Volatile.Write(ref _credentialSource, value);
    }

    /// <summary>
    /// The client the owner calls through, when its profile declares <see cref="AdapterProfile.Http"/>: bound by the
    /// graph to the resolved <see cref="Route"/> and <see cref="Credential"/> on the graph's clock, so the credential
    /// goes only to the route's origin. Null until the route is resolved (an <c>auto</c> route before reach), and for a
    /// node whose profile declares none. Built again when a run finds the route or the credential changed. A child
    /// speaks through its parent's client at its own route (or at the parent's, when its route is not an HTTP address).
    /// </summary>
    public AdapterHttp? Http => Parent is null ? Volatile.Read(ref _http) : ChildHttp();

    /// <summary>
    /// The state a layer attaches to this node, created once on first ask (the typed slot of core layer 5.2).
    /// </summary>
    public T Slot<T>(Func<AdapterNode, T> create) where T : class
    {
        ArgumentNullException.ThrowIfNull(create);
        return (T)_slots.GetOrAdd(typeof(T), static (_, state) => state.create(state.node), (create, node: this));
    }

    /// <summary>
    /// The child node for <paramref name="key"/>, created on first use (a route a request names, a data variant).
    /// Children are bounded by <see cref="NodeDeclaration.ChildCapacity"/>; the least recently used is evicted and
    /// created again, pending, when next asked for. A child needs its parent. A key that names one of the node's several
    /// declared <see cref="NodeDeclaration.Routes"/> is that route's child (<see cref="RouteChild"/>), and
    /// <paramref name="declare"/> is not called for it.
    /// </summary>
    /// <param name="key">What distinguishes the child under this node.</param>
    /// <param name="declare">Declares the child from its id; called once per creation.</param>
    public AdapterNode Child(string key, Func<string, NodeDeclaration> declare)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(declare);
        // A declared route's child has one declaration, core's; a key that names one is that child.
        if (RouteIndex(key) >= 0) return RouteChild(key);
        return _children.Get(key, childKey => _graph.DeclareChild(this, declare($"{Id}/{childKey}")));
    }

    /// <summary>
    /// The child for one of the routes of a node declared with several <see cref="NodeDeclaration.Routes"/>, created
    /// on first ask with core's declaration: this node's, with the child's id (<c>{Id}/{route}</c>), that one
    /// <see cref="NodeDeclaration.Route"/>, and no routes, steps, dependencies or requirement of its own. Reach reaches
    /// every route through this child, in declared order, and writes its result as the child's state, so a caller finds
    /// the first serving server by walking <see cref="NodeDeclaration.Routes"/> in order and reading each child's
    /// <see cref="Status"/>. A route child is how its parent reaches, not a node that stands on it: its
    /// <see cref="Status"/> and <see cref="Ready"/> are its own state, even during its parent's run. A route child
    /// answers only its own reach; call through the parent (await the parent's <see cref="Ready"/> first). Route
    /// children are the declaration's fixed set: the child capacity never evicts them.
    /// </summary>
    /// <param name="route">One of <see cref="NodeDeclaration.Routes"/>, compared ordinally.</param>
    /// <exception cref="ArgumentException">The node declares fewer than two routes, or <paramref name="route"/> is not
    /// one of them.</exception>
    public AdapterNode RouteChild(string route)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(route);
        if (_routes is null)
            throw new ArgumentException(
                $"'{Id}' declares fewer than two Routes, so it has no route children; use its own Route.", nameof(route));
        var index = RouteIndex(route);
        if (index < 0)
            throw new ArgumentException($"'{route}' is not one of the Routes '{Id}' declares.", nameof(route));
        if (Volatile.Read(ref _routes[index]) is { } existing) return existing;
        lock (_routeGate)
        {
            if (_routes[index] is { } raced) return raced;
            var child = _graph.DeclareChild(this, Declaration with
            {
                Id = $"{Id}/{route}",
                Required = false,
                Route = route,
                Routes = [],
                Dependencies = [],
                Steps = []
            }, isRoute: true);
            Volatile.Write(ref _routes[index], child);
            return child;
        }
    }

    private int RouteIndex(string route)
    {
        if (_routes is null) return -1;
        var routes = Declaration.Routes;
        for (var i = 0; i < routes.Count; i++)
            if (string.Equals(routes[i], route, StringComparison.Ordinal)) return i;
        return -1;
    }

    /// <summary>
    /// Forgets the child for <paramref name="key"/> (its target was changed, or a change to it was rolled back): its
    /// next use creates it again, pending, and runs it. Its failure, if any, no longer shows on this node. A route child
    /// forgotten keeps its place: it is created again in its route's slot, and the node's next run reaches it.
    /// </summary>
    /// <returns>Whether a child was forgotten.</returns>
    public bool Forget(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var index = RouteIndex(key);
        var forgotten = index >= 0 ? Interlocked.Exchange(ref _routes![index], null) is not null : _children.Forget(key);
        if (forgotten) _graph.Changed();
        return forgotten;
    }

    /// <summary>
    /// First use: returns when the node serves. A node not yet run, or unavailable for now, is run (one run however
    /// many callers ask) and awaited up to its <see cref="AdapterProfile.Timeout"/>; then, or for a node that cannot
    /// serve until its configuration changes, it throws: the exception its failing step threw, which names what to
    /// change in the step's own terms, or else <see cref="NodeNotReadyException"/> with the reason and the correction.
    /// </summary>
    public ValueTask Ready(CancellationToken ct = default)
        => _graph.Serves(this) ? ValueTask.CompletedTask : _graph.AwaitReady(this, ct);

    /// <summary>
    /// Runs the pipeline on this node now (the recheck trigger). A recheck doubts what the node stands on too: its
    /// parent and the nodes it depends on are rechecked first, each in the same way, so a dependency that still shows
    /// ready but has gone away is found before this node runs. Every run joins one already in flight.
    /// </summary>
    public Task Recheck(CancellationToken ct = default) => _graph.Recheck(this).WaitAsync(ct);

    /// <summary>The node's own state: what its last run or its worker said, before what it stands on and its children.</summary>
    internal NodeStatus Own => Volatile.Read(ref _own);

    internal AdapterGraph Graph => _graph;

    // The one write of a node's state, by the graph only; the graph's version moves after it.
    internal void Set(NodeStatus own)
    {
        Volatile.Write(ref _own, own);
        _graph.Changed();
    }

    // The children created so far, in the order the shown state names them: the route children in declared order, then
    // the keyed children (at most the child capacity) in creation order.
    internal AdapterNode[] Children()
    {
        var keyed = _children.Settled();
        if (keyed.Length > 1) Array.Sort(keyed, static (a, b) => a.Sequence.CompareTo(b.Sequence));
        if (_routes is null) return keyed;
        var all = new List<AdapterNode>(_routes.Length + keyed.Length);
        for (var i = 0; i < _routes.Length; i++)
            if (Volatile.Read(ref _routes[i]) is { } child) all.Add(child);
        all.AddRange(keyed);
        return [.. all];
    }

    internal void Resolve(string route) => Volatile.Write(ref _route, route);

    internal void Bind(AdapterHttp http) => Volatile.Write(ref _http, http);

    // A child's client follows its parent's: rebuilt (it holds nothing) whenever the parent's client is.
    private AdapterHttp? ChildHttp()
    {
        if (Parent!.Http is not { } parent) return null;
        if (Volatile.Read(ref _childHttp) is { } cached && ReferenceEquals(cached.From, parent)) return cached.Child;
        var child = Uri.TryCreate(Route, UriKind.Absolute, out var at) && (at.Scheme == Uri.UriSchemeHttp || at.Scheme == Uri.UriSchemeHttps)
            ? parent.At(at)
            : parent;
        Volatile.Write(ref _childHttp, new ChildHttpCache(parent, child));
        return child;
    }

    private sealed record ChildHttpCache(AdapterHttp From, AdapterHttp Child);

    /// <inheritdoc />
    public override string ToString() => $"{Id} ({Status.State})";
}
