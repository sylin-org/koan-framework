using System.Collections.Concurrent;
using System.Text;
using Koan.Core.Capabilities;
using Koan.Core.Diagnostics;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Observability.Health;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Providers;
using Koan.Core.Routes;
using Koan.Core.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.Core.Nodes;

/// <summary>
/// The host's one graph of provider sources and its initialization pipeline (core layers 5.2, 5.3 and 8; ARCH-0151
/// §10 and §11). It composes each node as it is declared, runs the tiers on a node one run at a time, moves the node
/// between states. A node stores its own state; everything else is a view computed from it when asked: its shown
/// <see cref="AdapterNode.Status"/>, <see cref="IsReady"/>, its health sample (<see cref="IHealthSource"/>, read when a
/// snapshot is taken) and its runtime fact (<see cref="IKoanFactSource"/>, read when the facts are asked for). Nothing
/// is pushed for a node, so no view can trail it.
/// </summary>
/// <remarks>
/// Triggers: startup (the host's starting phase runs every node known then, in the background), first use
/// (<see cref="AdapterNode.Ready"/>), recheck (<see cref="AdapterNode.Recheck"/>) and background retry (a run whose
/// verdict was "could not, for now" runs again after a delay). Readiness counts a node only when it is required.
/// </remarks>
public sealed class AdapterGraph : IDisposable, IHealthSource, IKoanFactSource
{
    /// <summary>The health component prefix of a node's sample: <c>node:</c> and the node's id.</summary>
    public const string HealthComponentPrefix = "node:";

    // Background retry: a node whose run could not finish for now runs again on this schedule, on the retry worker.
    private static readonly RetrySchedule Retry = new() { FirstDelay = TimeSpan.FromSeconds(2), MaxDelay = TimeSpan.FromMinutes(1) };

    private readonly IConfiguration? _configuration;
    private readonly IServiceDiscoveryCoordinator? _discovery;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Retries _retries;
    // Steps still running, with their node's timeout: a wait that ends (the host stopping, a deadline) leaves the step
    // running, and stopping waits for it, so no step is still at work once the host is gone.
    private readonly ConcurrentDictionary<Task, TimeSpan> _steps = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, AdapterNode> _byId = new(StringComparer.OrdinalIgnoreCase);
    private AdapterNode[] _nodes = [];
    private volatile bool _started;
    // Counts the writes a view depends on (a node's own state, its children, who is required); moved after each.
    private long _version;
    // Numbers the nodes in the order they are created (AdapterNode.Sequence).
    private long _sequence;

    /// <summary>Composes a graph over <paramref name="declarations"/>; a dependency cycle fails here.</summary>
    /// <param name="time">The host's clock; every instant and delay the graph uses comes from it.</param>
    /// <param name="declarations">The nodes known at composition.</param>
    /// <param name="configuration">Where credentials are read.</param>
    /// <param name="discovery">Resolves a route declared <c>auto</c>, or an explicit intent such as
    /// <c>zen-garden://service</c> (<see cref="ServiceIntent"/>), at reach.</param>
    /// <param name="logger">Where the startup summary and later changes are written.</param>
    /// <param name="environment">The host's environment, which decides what the host may do (core layer 7); a graph
    /// composed without one is judged as Production.</param>
    /// <param name="elections">The host's once-read <c>Koan:Providers</c> elections; derived from
    /// <paramref name="configuration"/> when omitted.</param>
    public AdapterGraph(
        TimeProvider time,
        IEnumerable<NodeDeclaration>? declarations = null,
        IConfiguration? configuration = null,
        IServiceDiscoveryCoordinator? discovery = null,
        ILogger<AdapterGraph>? logger = null,
        IHostEnvironment? environment = null,
        ProviderElections? elections = null)
    {
        Time = time ?? throw new ArgumentNullException(nameof(time));
        Environment = environment;
        _configuration = configuration;
        _discovery = discovery;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
        Elections = elections ?? (configuration is null ? ProviderElections.Empty : new ProviderElections(configuration));
        _retries = new Retries(this);
        foreach (var declaration in declarations ?? []) Declare(declaration);
    }

    /// <summary>The clock the graph reads.</summary>
    public TimeProvider Time { get; }

    /// <summary>The host's <c>Koan:Providers</c> elections read once at startup.</summary>
    public ProviderElections Elections { get; }

    /// <summary>The environment of the host the graph belongs to; null when it was composed without one.</summary>
    internal IHostEnvironment? Environment { get; }

    /// <summary>The host's own <c>Koan:AllowMagicInProduction</c>; false when the graph has no configuration.</summary>
    internal bool AllowsMagicInProduction
        => _configuration is not null &&
           bool.TryParse(_configuration[Infrastructure.Constants.Configuration.Koan.AllowMagicInProduction], out var allowed) &&
           allowed;

    /// <summary>The nodes of the graph, by dense number (children are not listed: they belong to their parent).</summary>
    public IReadOnlyList<AdapterNode> Nodes => Volatile.Read(ref _nodes);

    /// <summary>Whether every required node serves.</summary>
    public bool IsReady
    {
        get
        {
            foreach (var node in Nodes)
            {
                if (node.Required && !Serves(node)) return false;
            }

            return true;
        }
    }

    /// <summary>The node with <paramref name="id"/>.</summary>
    public AdapterNode Node(string id)
        => TryGetNode(id, out var node)
            ? node
            : throw new KeyNotFoundException($"No node '{id}' is declared in this host's graph.");

    /// <summary>Finds the node with <paramref name="id"/>.</summary>
    public bool TryGetNode(string id, out AdapterNode node)
    {
        lock (_gate) return _byId.TryGetValue(id, out node!);
    }

    /// <summary>
    /// Adds a node and composes it (no I/O). Declaring an id that exists returns the node already there. A node
    /// declared after startup is run at once in the background.
    /// </summary>
    public AdapterNode Declare(NodeDeclaration declaration)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentException.ThrowIfNullOrWhiteSpace(declaration.Id);
        AdapterNode node;
        lock (_gate)
        {
            if (_byId.TryGetValue(declaration.Id, out var existing)) return existing;
            var capabilities = declaration.Owner is { } owner ? CapabilityBinding.Of(owner) : CapabilityBinding.None;
            RefuseCycle(declaration, capabilities);
            node = Composed(declaration, parent: null, isRoute: false, prebound: capabilities);
            _byId[declaration.Id] = node;
            Volatile.Write(ref _nodes, [.. _nodes, node]);
            MarkRequired();
            // Who is required is part of what a node's fact and health show.
            Changed();
        }

        if (_started && node.Status.State == NodeState.Pending) _ = Run(node);
        return node;
    }

    /// <summary>
    /// Replaces a declared node's dependencies with one edge to an existing provider. A missing target or a
    /// cycle refuses the change before publication. Once started, the graph runs the node on the new edge.
    /// </summary>
    public void Rebind(AdapterNode dependent, NodeDependency next)
    {
        ArgumentNullException.ThrowIfNull(dependent);
        lock (_gate)
        {
            if (!_byId.TryGetValue(dependent.Id, out var declared) || !ReferenceEquals(dependent, declared))
                throw new ArgumentException($"Node '{dependent.Id}' is not declared in this graph.", nameof(dependent));

            var target = next.NodeId ?? next.Capability?.Name;
            if (target is null || !ProvidersUnlocked(next).Any())
                throw new InvalidOperationException(
                    $"Cannot rebind dependency path {dependent.Id} -> {target ?? "(unspecified)"}: the target is not declared.");

            var declaration = dependent.Declaration with { Dependencies = [next] };
            RefuseCycle(declaration, dependent.Capabilities);
            dependent.UpdateDeclaration(declaration);
            if (_started) dependent.Set(Pending("Rebinding dependencies."));
            MarkRequired();
            Changed();
        }

        if (_started) _ = RunRebound(dependent);
    }

    private async Task RunRebound(AdapterNode dependent)
    {
        Task? previous;
        lock (dependent.Gate) previous = dependent.Running;
        if (previous is not null) await previous.ConfigureAwait(false);
        if (_stopping.IsCancellationRequested) return;
        await Run(dependent).ConfigureAwait(false);
    }

    // A new child may evict another, which changes what its parent shows.
    internal AdapterNode DeclareChild(AdapterNode parent, NodeDeclaration declaration, bool isRoute = false)
    {
        var child = Composed(declaration, parent, isRoute);
        Changed();
        return child;
    }

    /// <summary>Runs the startup trigger: every node known now, in parallel; then one summary of what is not ready.</summary>
    internal async Task Start()
    {
        _started = true;
        var nodes = Nodes;
        try
        {
            await Task.WhenAll(nodes.Select(Run)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            return;
        }

        Summarize(nodes);
    }

    /// <summary>
    /// Stops the pipeline: no step starts and no retry is scheduled, runs in flight are cancelled, and the returned task
    /// ends once every step still running has returned, or once the longest of their nodes' timeouts has passed.
    /// </summary>
    internal async Task Stop(CancellationToken ct = default)
    {
        if (!_stopping.IsCancellationRequested) _stopping.Cancel();
        await _retries.StopAsync(ct).ConfigureAwait(false);
        var running = _steps.ToArray();
        if (running.Length == 0) return;

        var all = Task.WhenAll(running.Select(static step => step.Key));
        var bound = running.Max(static step => step.Value);
        try
        {
            await all.WaitAsync(bound, Time, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _logger.LogWarning("{Count} initialization step(s) did not return within {Seconds} s of the host stopping.",
                _steps.Count, bound.TotalSeconds);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception) when (all.IsCompleted)
        {
            // A step's failure is its node's verdict, recorded when the run ended.
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Stop().GetAwaiter().GetResult();
        _retries.Dispose();
        foreach (var node in Nodes)
        {
            lock (node.Gate)
            {
                node.RetiredHttp?.Dispose();
                node.OwnedHttp?.Dispose();
            }
        }

        _stopping.Dispose();
    }

    /// <summary>Runs the pipeline on <paramref name="node"/>, or returns the run already in flight.</summary>
    internal Task Run(AdapterNode node)
    {
        TaskCompletionSource done;
        lock (node.Gate)
        {
            if (node.Running is { } running) return running;
            done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            node.Running = done.Task;
        }

        _ = Execute(node, done);
        return done.Task;
    }

    /// <summary>Rechecks what <paramref name="node"/> stands on, depth first, then runs it; a node reached twice runs
    /// once.</summary>
    internal async Task Recheck(AdapterNode node)
    {
        var rechecked = new HashSet<AdapterNode>(ReferenceEqualityComparer.Instance);
        await Recheck(node, rechecked).ConfigureAwait(false);
    }

    private async Task Recheck(AdapterNode node, HashSet<AdapterNode> rechecked)
    {
        if (!rechecked.Add(node)) return;
        if (node.Parent is { } parent) await Recheck(parent, rechecked).ConfigureAwait(false);
        foreach (var (target, _) in Targets(node))
        {
            if (target is not null) await Recheck(target, rechecked).ConfigureAwait(false);
        }

        await Run(node).ConfigureAwait(false);
    }

    // First use of a node that does not serve: its own run, when its own state is what fails; otherwise the first target
    // it stands on that cannot serve, awaited in the same way.
    internal async ValueTask AwaitReady(AdapterNode node, CancellationToken ct)
    {
        var own = node.Own;
        if (!own.Serves)
        {
            if (own.State == NodeState.Inactive || (own.State == NodeState.Unavailable && !node.RetryLater))
                throw NotReady(node, node.Status);

            var timeout = node.Declaration.Profile.Timeout;
            try
            {
                await Run(node).WaitAsync(timeout, Time, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw new NodeNotReadyException(node.Id, node.Status, timeout);
            }

            if (!node.Own.Serves) throw NotReady(node, node.Status);
        }

        foreach (var (target, required) in Needs(node))
        {
            if (!required || (target is not null && Serves(target))) continue;
            if (target is null) throw NotReady(node, node.Status);
            await AwaitReady(target, ct).ConfigureAwait(false);
        }

        if (!Serves(node)) throw NotReady(node, node.Status);
    }

    // The failing step's own exception when the run failed by one, otherwise the node's reason and correction.
    private static Exception NotReady(AdapterNode node, NodeStatus status)
    {
        node.Failure?.Throw();
        return new NodeNotReadyException(node.Id, status, waited: null);
    }

    private AdapterNode Composed(
        NodeDeclaration declaration,
        AdapterNode? parent,
        bool isRoute = false,
        CapabilityBinding? prebound = null)
    {
        var node = new AdapterNode(this, declaration, parent, Pending("Waiting for its first run."), isRoute);
        if (prebound is not null) node.Capabilities = prebound;
        if (Compose(node) is { } verdict) node.Set(StatusOf(verdict, node));
        return node;
    }

    private async Task Execute(AdapterNode node, TaskCompletionSource done)
    {
        Action settle;
        try
        {
            await Task.Yield();
            var verdict = await Initialize(node, _stopping.Token).ConfigureAwait(false);
            settle = () => Swap(node, verdict);
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            settle = () => Moved(node, new NodeStatus(NodeState.Inactive, AdapterReason.Stopping, "The host is stopping.",
                null, Time.GetUtcNow()));
        }
        catch (Exception error)
        {
            var probe = ProbeResult.From(error, "See the node's log for the failure, and recheck it once fixed.");
            settle = () => Swap(node, StepVerdict.CouldNot(probe.Reason!.Value, probe.Message, probe.Correction!));
        }

        // The verdict and the end of the run are one step under the node's gate: a caller that sees the verdict and asks
        // for a run (a recheck) starts a new one, never joins this run that has already decided. A node reached from
        // here (a dependent run again) is taken after this one; the graph is acyclic, so the order is too.
        try
        {
            lock (node.Gate)
            {
                try
                {
                    settle();
                }
                finally
                {
                    node.Running = null;
                }
            }
        }
        finally
        {
            done.TrySetResult();
        }
    }

    // Compose: no I/O. The owner's capabilities, bound once (the probe is the binding's); the route; the credential's
    // presence and source; the profile. A verdict here holds until a recheck.
    private StepVerdict? Compose(AdapterNode node)
    {
        var declaration = node.Declaration;
        if (declaration.Owner is { } owner && ReferenceEquals(node.Capabilities, CapabilityBinding.None))
            node.Capabilities = CapabilityBinding.Of(owner);

        if (declaration.Route is not null && declaration.Routes.Count > 0)
        {
            return StepVerdict.CouldNot(AdapterReason.Misconfigured,
                $"'{declaration.Id}' declares both a Route and Routes ({declaration.Routes.Count}).",
                "Declare Route for one server, or Routes for several in the order they are tried; never both.",
                untilChanged: true);
        }

        if (node.Capabilities.Has(typeof(IAdapterProbe)) && string.IsNullOrWhiteSpace(node.Route))
        {
            return StepVerdict.CouldNot(AdapterReason.NotConfigured,
                $"No route is configured for '{declaration.Id}', and none was discovered.",
                "Configure the route, or set it to auto to discover it.",
                untilChanged: true);
        }

        var credential = declaration.Profile.Credential;
        if (credential.Need != CredentialNeed.None)
        {
            if (credential.TryResolve(_configuration, out var secret, out var source))
            {
                node.Credential = secret;
                node.CredentialSource = source;
            }
            else
            {
                node.Credential = null;
                node.CredentialSource = null;
                if (credential.Need == CredentialNeed.Required)
                {
                    var sources = string.Join(", ", credential.Sources);
                    return StepVerdict.CouldNot(AdapterReason.NotConfigured,
                        $"No credential was found for '{declaration.Id}'.",
                        $"Provide the credential through one of: {sources}.",
                        untilChanged: true);
                }
            }
        }

        var timeout = declaration.Profile.Timeout;
        if (timeout <= TimeSpan.Zero || timeout == System.Threading.Timeout.InfiniteTimeSpan)
        {
            return StepVerdict.CouldNot(AdapterReason.Misconfigured,
                $"The profile of '{declaration.Id}' declares a timeout of {timeout}.",
                "Set the profile's Timeout to a positive, finite duration.",
                untilChanged: true);
        }

        if (declaration.Profile.Names is { MaxBytes: <= 0 } names)
        {
            return StepVerdict.CouldNot(AdapterReason.Misconfigured,
                $"The profile of '{declaration.Id}' declares a longest name of {names.MaxBytes} bytes.",
                "Set the profile's Names.MaxBytes to a positive byte count, or leave it unset for no limit.",
                untilChanged: true);
        }

        return BindHttp(node);
    }

    // The owner's client (core 5.5): built from the profile's Http on the node's resolved route and credential, on the
    // graph's clock. None while the route is unresolved; built again only when the route or the credential changed.
    // A child takes its parent's client (AdapterNode.Http) and binds nothing here.
    private StepVerdict? BindHttp(AdapterNode node)
    {
        if (node.Parent is not null || node.Declaration.Profile.Http is not { } profile) return null;
        var route = node.Route;
        if (string.IsNullOrWhiteSpace(route) || string.Equals(route, "auto", StringComparison.OrdinalIgnoreCase) ||
            ServiceIntent.Is(route))
        {
            return null;
        }

        lock (node.Gate)
        {
            if (node.OwnedHttp is not null && node.HttpRoute == route && node.HttpCredential == node.Credential)
                return null;
            AdapterHttp built;
            try
            {
                built = AdapterHttp.Create(profile, new Uri(route, UriKind.RelativeOrAbsolute), node.Credential, Time);
            }
            catch (Exception error) when (error is ArgumentException or UriFormatException)
            {
                return StepVerdict.CouldNot(AdapterReason.Misconfigured,
                    $"The HTTP declaration of '{node.Id}' cannot be bound to its route '{Redactor.DeIdentify(route)}': {error.Message}",
                    "Configure an absolute http or https route, and a profile whose Http declaration is valid.",
                    untilChanged: true);
            }

            node.RetiredHttp?.Dispose();
            node.RetiredHttp = node.OwnedHttp;
            node.OwnedHttp = built;
            node.HttpRoute = route;
            node.HttpCredential = node.Credential;
            node.Bind(built);
            return null;
        }
    }

    private async Task<StepVerdict> Initialize(AdapterNode node, CancellationToken stopping)
    {
        if (Compose(node) is { } composed) return composed;

        var degraded = await Dependencies(node, stopping).ConfigureAwait(false);
        if (degraded is { State: NodeState.Unavailable }) return degraded;

        if (await Reach(node, stopping).ConfigureAwait(false) is { } unreached) return unreached;

        var steps = node.Declaration.Steps
            .Where(static step => step.Tier > InitializationTier.Reach)
            .OrderBy(static step => step.Tier)
            .ThenBy(static step => step.Order)
            .ThenBy(static step => step.Id, StringComparer.Ordinal)
            .ToArray();
        List<string>? notes = null;
        foreach (var step in steps)
        {
            var verdict = await RunStep(node, step, stopping).ConfigureAwait(false);
            if (verdict.State == NodeState.Unavailable) return verdict;
            if (verdict.State == NodeState.Degraded) degraded ??= verdict;
            else if (verdict.Message.Length > 0) (notes ??= []).Add(verdict.Message);
        }

        // A fine step's message shows on a ready node, every one in step order; a limit outranks them.
        return degraded ?? (notes is null ? StepVerdict.Fine : StepVerdict.FineWith(string.Join("; ", notes)));
    }

    // The run's dependency step: each target that cannot serve is given its run (up to this node's timeout), then the
    // one rule, Standing, says what the node stands on.
    private async Task<StepVerdict?> Dependencies(AdapterNode node, CancellationToken stopping)
    {
        foreach (var (target, _) in Needs(node))
        {
            if (target is null || Serves(target) || target.Own.State == NodeState.Inactive) continue;
            try
            {
                await Run(target).WaitAsync(node.Declaration.Profile.Timeout, Time, stopping).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Still running: the dependency is reported as it stands.
            }
        }

        return Standing(node) is not { } standing
            ? null
            : standing.State == NodeState.Unavailable
                ? StepVerdict.CouldNot(AdapterReason.MissingDependency, standing.Message, standing.Correction!,
                    untilChanged: standing.Unanswered)
                : StepVerdict.Degraded(AdapterReason.MissingDependency, standing.Message, standing.Correction!);
    }

    // What a node stands on, failing: the first required target that cannot serve (or a required need nothing answers)
    // makes it unavailable; else the first optional one makes it degraded; null when everything serves. The one rule,
    // read by the run's dependency step and by the node's shown state.
    private Footing? Standing(AdapterNode node)
    {
        Footing? degraded = null;
        foreach (var (target, required) in Needs(node))
        {
            if (target is null)
            {
                return new Footing(NodeState.Unavailable, $"'{node.Id}' needs something no node in this host provides.",
                    "Reference and configure the package that provides it.", node.Own.At, Unanswered: true);
            }

            if (Serves(target)) continue;
            var status = target.Status;
            var waiting = $"Waiting on '{target.Id}', which is {status.State.ToString().ToLowerInvariant()}"
                          + (status.Reason is { } reason ? $" ({reason})." : ".");
            var correction = status.Correction ?? $"Make '{target.Id}' ready.";
            if (required) return new Footing(NodeState.Unavailable, waiting, correction, status.At, Unanswered: false);
            degraded ??= new Footing(NodeState.Degraded, waiting, correction, status.At, Unanswered: false);
        }

        return degraded;
    }

    private sealed record Footing(NodeState State, string Message, string? Correction, DateTimeOffset At, bool Unanswered);

    // Whether a call may go through the node: its own state serves, and so does every required target it stands on.
    // A route child does not stand on its parent: it serves on its own state. Reads own states only: no lock, no
    // children, no allocation for a node without needs.
    internal bool Serves(AdapterNode node)
    {
        var nodes = Nodes;
        return Serves(node, nodes, nodes.Count);
    }

    // Two concurrent graph edits can straddle a lock-free walk. A path longer than the graph
    // has combined edges from different declarations and cannot establish readiness.
    private static bool Serves(AdapterNode node, IReadOnlyList<AdapterNode> nodes, int remaining)
    {
        if (!node.Own.Serves) return false;
        if (node.Parent is { } parent && !node.IsRoute && !Serves(parent, nodes, remaining)) return false;
        var dependencies = node.Declaration.Dependencies;
        for (var i = 0; i < dependencies.Count; i++)
        {
            var dependency = dependencies[i];
            if (!dependency.Required) continue;
            var found = false;
            for (var j = 0; j < nodes.Count; j++)
            {
                var target = nodes[j];
                if (!Provides(target, dependency)) continue;
                found = true;
                if (remaining == 0 || !Serves(target, nodes, remaining - 1)) return false;
            }

            if (!found) return false;
        }

        return true;
    }

    // The node's shown state: its own; then what it stands on; then, for a node itself ready, its children (one rule:
    // while one or more children are unavailable it shows as degraded, with the first of them for reason, message and
    // correction: route children in declared order, then keyed children in creation order, as AdapterNode.Children
    // lists them). Children are not shown one by one; their parent's state carries them.
    internal NodeStatus Shown(AdapterNode node)
    {
        var own = node.Own;
        if (!own.Serves) return own;
        var standing = Standing(node);
        if (standing is { State: NodeState.Unavailable })
            return new NodeStatus(NodeState.Unavailable, AdapterReason.MissingDependency, standing.Message,
                standing.Correction, standing.At);
        if (own.State != NodeState.Ready) return own;
        if (standing is not null)
            return new NodeStatus(NodeState.Degraded, AdapterReason.MissingDependency, standing.Message,
                standing.Correction, standing.At);

        AdapterNode? firstChild = null;
        NodeStatus? first = null;
        var count = 0;
        foreach (var child in node.Children())
        {
            var status = child.Own;
            if (status.State != NodeState.Unavailable) continue;
            count++;
            if (firstChild is not null) continue;
            firstChild = child;
            first = status;
        }

        if (first is null) return own;
        var lead = count == 1 ? "One of its targets cannot serve" : $"{count} of its targets cannot serve";
        return new NodeStatus(NodeState.Degraded, first.Reason, $"{lead}; '{firstChild!.Id}': {first.Message}",
            first.Correction, first.At);
    }

    // The nodes a node stands on, with whether it needs each: its parent first, then its declared dependencies; a null
    // node is a required need nothing answers. A route child is how its parent reaches, not a node that stands on it:
    // its parent is not among its needs, so its shown state and its Ready are its own, and its run never waits on its
    // parent's. A caller is refused by a refused parent by awaiting the parent first.
    private List<(AdapterNode? Node, bool Required)> Needs(AdapterNode node)
    {
        var needs = Targets(node);
        if (node.Parent is { } parent && !node.IsRoute) needs.Insert(0, (parent, true));
        return needs;
    }

    // The nodes a node needs, with whether it needs each; a null node is a required need nothing answers.
    private List<(AdapterNode? Node, bool Required)> Targets(AdapterNode node)
    {
        var targets = new List<(AdapterNode?, bool)>();
        foreach (var dependency in node.Declaration.Dependencies)
        {
            var found = Providers(dependency).ToArray();
            if (found.Length == 0 && dependency.Required) targets.Add((null, true));
            targets.AddRange(found.Select(target => ((AdapterNode?)target, dependency.Required)));
        }

        return targets;
    }

    private static bool Provides(AdapterNode node, NodeDependency dependency)
        => dependency.NodeId is { } id
            ? string.Equals(node.Id, id, StringComparison.OrdinalIgnoreCase)
            : node.Capabilities.Has(dependency.Capability!);

    private IEnumerable<AdapterNode> Providers(NodeDependency dependency)
        => dependency.NodeId is { } id
            ? TryGetNode(id, out var node) ? [node] : []
            : Nodes.Where(node => node.Capabilities.Has(dependency.Capability!));

    // Reach: a node probes its route. A node declared with several routes reaches through them instead, in declared
    // order, each as its own child (keyed by the route) whose result is that child's own state; the node is reached
    // when any route answered, otherwise it takes the first route's verdict. The children are reached inside the
    // node's run, so nothing waits on a parent's run here; a child that is down is run again on its next Ready.
    private async Task<StepVerdict?> Reach(AdapterNode node, CancellationToken stopping)
    {
        var probe = node.Capabilities.Get<IAdapterProbe>();
        var routes = node.Declaration.Routes;
        if (routes.Count <= 1) return probe is null ? null : await Reach(node, probe, stopping).ConfigureAwait(false);

        StepVerdict? first = null;
        var reached = false;
        foreach (var route in routes)
        {
            var child = node.RouteChild(route);
            // A probe-less owner has nothing to reach: each route's child is reached the way a probe-less node is.
            var verdict = Compose(child)
                          ?? (probe is null ? null : await Reach(child, probe, stopping).ConfigureAwait(false))
                          ?? StepVerdict.Fine;
            lock (child.Gate) Swap(child, verdict);
            if (verdict.State == NodeState.Unavailable) first ??= verdict;
            else reached = true;
        }

        return reached ? null : first;
    }

    private async Task<StepVerdict?> Reach(AdapterNode node, IAdapterProbe probe, CancellationToken stopping)
    {
        var declaration = node.Declaration;
        var route = node.Route!;

        if (string.Equals(route, "auto", StringComparison.OrdinalIgnoreCase))
        {
            if (_discovery is null)
            {
                return StepVerdict.CouldNot(AdapterReason.NotConfigured,
                    $"The route of '{node.Id}' is auto, and this host has no discovery.",
                    "Configure the route explicitly.",
                    untilChanged: true);
            }

            var found = await _discovery.DiscoverService(
                declaration.DiscoveryService ?? node.Id, DiscoveryFor(declaration), stopping).ConfigureAwait(false);
            if (!found.IsSuccessful || string.IsNullOrWhiteSpace(found.ServiceUrl))
            {
                return StepVerdict.CouldNot(found.Probe?.Reason ?? AdapterReason.Unreachable,
                    found.ErrorMessage ?? $"Discovery found no route for '{node.Id}'.",
                    found.Correction ?? "Start the service where discovery looks, or configure the route.");
            }

            node.Resolve(found.ServiceUrl);
            return BindHttp(node);
        }

        if (ServiceIntent.Is(route)) return await Place(node, route, stopping).ConfigureAwait(false);

        var answer = await ProbeResult.Within(probe, route, declaration.Profile.Timeout, Time, stopping).ConfigureAwait(false);
        if (answer.Reachable) return null;
        // A refusal proves the server is there; with a credential in hand, the steps that present it decide.
        if (answer.Reason == AdapterReason.Unauthenticated && node.Credential is not null) return null;
        return StepVerdict.CouldNot(answer.Reason!.Value, answer.Message, answer.Correction!,
            untilChanged: answer.Reason is not (AdapterReason.Unreachable or AdapterReason.MissingDependency));
    }

    // An explicit intent (zen-garden://service) is a placement the host must satisfy: discovery resolves it, or the node
    // is misconfigured and says so. It never falls back to automatic discovery, and the probe never sees the intent.
    private async Task<StepVerdict?> Place(AdapterNode node, string intent, CancellationToken stopping)
    {
        var declaration = node.Declaration;
        var shown = Redactor.DeIdentify(intent);
        const string correction = "Reference and enable the discovery source the intent names (Koan.ZenGarden for " +
                                  "zen-garden://), with a ready offering for the service, or configure the route " +
                                  "explicitly. An explicit intent never falls back to automatic discovery.";
        if (_discovery is null)
        {
            return StepVerdict.CouldNot(AdapterReason.Misconfigured,
                $"The route of '{node.Id}' is the explicit intent '{shown}', and this host has no discovery to satisfy it.",
                correction,
                untilChanged: true);
        }

        var found = await _discovery.ResolveServiceIntent(
            declaration.DiscoveryService ?? node.Id, intent, DiscoveryFor(declaration), stopping).ConfigureAwait(false);
        if (!found.IsSuccessful || string.IsNullOrWhiteSpace(found.ServiceUrl))
        {
            var why = string.IsNullOrWhiteSpace(found.ErrorMessage) ? "it resolved no route" : found.ErrorMessage;
            // Only a cause waiting cannot fix (no source for the scheme, an invalid intent) stops the retry; a source or
            // offering that is not ready yet is run again, as the automatic route is.
            return StepVerdict.CouldNot(found.UntilChanged ? AdapterReason.Misconfigured : found.Probe?.Reason ?? AdapterReason.Misconfigured,
                $"The explicit intent '{shown}' of '{node.Id}' could not be satisfied: {why}",
                found.Correction is { Length: > 0 } given ? $"{given} {correction}" : correction,
                untilChanged: found.UntilChanged);
        }

        node.Resolve(found.ServiceUrl);
        return BindHttp(node);
    }

    private DiscoveryContext DiscoveryFor(NodeDeclaration declaration) => new()
    {
        OrchestrationMode = KoanEnv.OrchestrationMode,
        Configuration = _configuration!,
        Environment = Environment,
        HealthCheckTimeout = declaration.Profile.Timeout,
        Time = Time
    };

    private async Task<StepVerdict> RunStep(AdapterNode node, IInitializationStep step, CancellationToken stopping)
    {
        var timeout = node.Declaration.Profile.Timeout;
        using var deadline = new CancellationTokenSource(timeout, Time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stopping, deadline.Token);
        try
        {
            // Waits on the linked token, so the step's own token is cancelled before this wait ends and disposes it.
            // The step may still be running then: it is tracked until it returns, and stopping waits for it.
            return await Tracked(node, step, timeout, stopping, linked.Token).WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException)
        {
            return StepVerdict.CouldNot(AdapterReason.Unreachable,
                $"Step '{step.Id}' did not answer within {timeout.TotalSeconds:0.###} s.",
                "Make the service answer in time, or raise the node's timeout.");
        }
        catch (Exception error)
        {
            var probe = ProbeResult.From(error, $"Fix what step '{step.Id}' reports, then recheck the node.");
            return StepVerdict.CouldNot(probe.Reason!.Value, $"Step '{step.Id}': {probe.Message}", probe.Correction!)
                .Threw(error);
        }
    }

    // Only the pipeline moves a node: the verdict becomes the node's own state, and the change reaches the nodes that
    // wait on it. A retry is scheduled before the state shows, so a reader that sees "for now" finds its retry due.
    private void Swap(AdapterNode node, StepVerdict verdict)
    {
        node.RetryLater = verdict.RetryLater;
        node.Attempts = verdict.RetryLater ? node.Attempts + 1 : 0;
        node.Failure = verdict.Error;
        if (node.Parent is null && verdict.RetryLater && verdict.Reason != AdapterReason.MissingDependency) Due(node);
        Moved(node, StatusOf(verdict, node));
    }

    // A node's new own state: a run's verdict, or what its worker reports. Written once; what the node shows, and what
    // its parent and dependents show, follow from it when read. The change is logged, and a node that comes to serve
    // reaches the nodes waiting on it.
    internal void Moved(AdapterNode node, NodeStatus moved)
    {
        var before = node.Own;
        node.Set(moved);
        if (_started && before.State != moved.State)
        {
            if (node.Parent is null && moved.Serves)
                _logger.LogInformation("Node {Node} is {State}.", node.Id, moved.State);
            else if (moved.State == NodeState.Unavailable && before.State != NodeState.Pending)
                _logger.LogWarning("Node {Node} is {State} ({Reason}): {Message} {Correction}", node.Id, moved.State,
                    moved.Reason, moved.Message, moved.Correction);
        }

        if (node.Parent is null && !before.Serves && moved.Serves) Arrived(node);
    }

    // A node came to serve: each node that depends on it and whose own run stopped waiting for a dependency runs again;
    // one that serves itself now serves in full, so the nodes that depend on it are reached in turn.
    private void Arrived(AdapterNode changed)
    {
        if (_stopping.IsCancellationRequested) return;
        var reached = new HashSet<AdapterNode>(ReferenceEqualityComparer.Instance) { changed };
        var pending = new Queue<AdapterNode>([changed]);
        while (pending.TryDequeue(out var arrived))
        {
            foreach (var dependent in Nodes)
            {
                if (reached.Contains(dependent) || !Targets(dependent).Any(target => ReferenceEquals(target.Node, arrived)))
                    continue;
                reached.Add(dependent);
                var own = dependent.Own;
                if (!own.Serves && own.Reason == AdapterReason.MissingDependency) _ = Run(dependent);
                else if (own.Serves) pending.Enqueue(dependent);
            }
        }
    }

    // A write a view depends on: moved after the write, so a reader that sees the new version sees what it counts.
    internal void Changed() => Interlocked.Increment(ref _version);

    internal long NextSequence() => Interlocked.Increment(ref _sequence);

    /// <inheritdoc />
    public long Version => Volatile.Read(ref _version);

    // Registered before the step is called, so a step that blocks before it first yields is waited for too; once
    // registered, a stop that has begun lets it start no more.
    private async Task<StepVerdict> Tracked(
        AdapterNode node, IInitializationStep step, TimeSpan timeout, CancellationToken stopping, CancellationToken ct)
    {
        var returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _steps[returned.Task] = timeout;
        try
        {
            stopping.ThrowIfCancellationRequested();
            return await step.Run(node, ct).ConfigureAwait(false);
        }
        finally
        {
            _steps.TryRemove(returned.Task, out _);
            returned.TrySetResult();
        }
    }

    // Marks the node due on the retry schedule and wakes the retry worker; past the schedule's limit, nothing is due.
    private void Due(AdapterNode node)
    {
        if (_stopping.IsCancellationRequested || Retry.Delay(node.Attempts) is not { } delay) return;
        Interlocked.Exchange(ref node.RetryAt, (Time.GetUtcNow() + delay).UtcTicks);
        _retries.Wake();
    }

    // The background retry trigger: one loop for the graph, started on the first retry and stopped with the graph. It
    // runs each node that is due and sleeps on the host's clock until the next one is, or until a node becomes due.
    private sealed class Retries(AdapterGraph graph) : AdapterWorker(graph.Time, TimeSpan.FromSeconds(5))
    {
        private readonly SemaphoreSlim _due = new(0, 1);

        public void Wake()
        {
            _ = StartAsync(CancellationToken.None);
            if (_due.CurrentCount > 0) return;
            try
            {
                _due.Release();
            }
            catch (SemaphoreFullException)
            {
            }
        }

        protected override async Task Work(CancellationToken stopping)
        {
            // Off the waker's thread: the first wake starts this loop from inside a node's settle step, under that
            // node's gate, and a pass may run another node.
            await Task.Yield();
            while (!stopping.IsCancellationRequested)
            {
                var now = Time.GetUtcNow().UtcTicks;
                var next = long.MaxValue;
                foreach (var node in graph.Nodes)
                {
                    var at = Volatile.Read(ref node.RetryAt);
                    if (at == 0) continue;
                    if (at > now)
                    {
                        next = Math.Min(next, at);
                        continue;
                    }

                    if (Interlocked.CompareExchange(ref node.RetryAt, 0, at) == at && node.RetryLater && !node.Own.Serves)
                        _ = graph.Run(node);
                }

                using var cycle = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                var delay = next == long.MaxValue ? Timeout.InfiniteTimeSpan : TimeSpan.FromTicks(next - now);
                await Task.WhenAny(_due.WaitAsync(cycle.Token), Task.Delay(delay, Time, cycle.Token)).ConfigureAwait(false);
                cycle.Cancel();
            }
        }

        public override void Dispose()
        {
            base.Dispose();
            _due.Dispose();
        }
    }

    private NodeStatus StatusOf(StepVerdict verdict, AdapterNode node)
    {
        if (verdict.State == NodeState.Ready)
            return new NodeStatus(NodeState.Ready, null, verdict.Message.Length > 0 ? verdict.Message : "Ready.", null, Time.GetUtcNow());
        // Not configured or turned off, on a node nobody requires, is not in use: inactive, not a failure. A required
        // node in either stays unavailable, with its reason.
        var state = verdict.State == NodeState.Unavailable && !verdict.RetryLater && !node.Required &&
                    verdict.Reason is AdapterReason.NotConfigured or AdapterReason.Disabled
            ? NodeState.Inactive
            : verdict.State;
        return new NodeStatus(state, verdict.Reason, verdict.Message, verdict.Correction, Time.GetUtcNow());
    }

    private NodeStatus Pending(string message) => new(NodeState.Pending, null, message, null, Time.GetUtcNow());

    /// <summary>Each node's runtime fact, a view of its status as it stands now.</summary>
    public IEnumerable<KoanFactDescriptor> Facts() => Nodes.Select(Fact);

    private static KoanFactDescriptor Fact(AdapterNode node)
    {
        var status = node.Status;
        var state = status.State.ToString().ToLowerInvariant();
        var reason = status.Reason?.ToString();
        return new KoanFactDescriptor(
            Code: Infrastructure.Constants.Diagnostics.Codes.NodeStatus,
            Kind: KoanFactKind.Health,
            State: status.State switch
            {
                NodeState.Ready => KoanFactState.Healthy,
                NodeState.Degraded => KoanFactState.Degraded,
                NodeState.Unavailable => KoanFactState.Rejected,
                _ => KoanFactState.Observed
            },
            Subject: node.Id,
            Summary: string.IsNullOrWhiteSpace(status.Message) ? state : $"{state}: {status.Message}",
            ReasonCode: reason ?? state,
            Correction: status.Correction,
            Source: node.Family,
            CorrelationId: node.Required ? "required" : "optional",
            ObservedAtUtc: status.At);
    }

    /// <summary>Each node's health sample, a view of its status as it stands now.</summary>
    public IEnumerable<HealthSample> Samples() => Nodes.Select(Sample);

    private static HealthSample Sample(AdapterNode node)
    {
        var status = node.Status;
        var required = node.Required ? "true" : "false";
        var facts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["state"] = status.State.ToString().ToLowerInvariant(),
            ["required"] = required,
            ["critical"] = required
        };
        if (status.Reason is { } reason) facts["reason"] = reason.ToString();
        if (status.Correction is not null) facts["correction"] = status.Correction;
        var health = status.State switch
        {
            NodeState.Ready or NodeState.Inactive => HealthStatus.Healthy,
            NodeState.Degraded => HealthStatus.Degraded,
            NodeState.Pending => node.Required ? HealthStatus.Unhealthy : HealthStatus.Unknown,
            _ => node.Required ? HealthStatus.Unhealthy : HealthStatus.Degraded
        };
        return new HealthSample(HealthComponentPrefix + node.Id, health, status.Message, status.At, null, facts);
    }

    private void Summarize(IReadOnlyList<AdapterNode> nodes)
    {
        var troubled = nodes.Where(static node => node.Status.State is NodeState.Degraded or NodeState.Unavailable)
            .ToArray();
        if (troubled.Length == 0)
        {
            _logger.LogDebug("Nodes: {Count} initialized, none degraded or unavailable.", nodes.Count);
            return;
        }

        var block = new StringBuilder();
        block.Append("Nodes not ready after startup (").Append(troubled.Length).Append(" of ").Append(nodes.Count)
            .Append("):");
        foreach (var node in troubled)
        {
            var status = node.Status;
            block.AppendLine().Append("  ").Append(node.Id).Append(node.Required ? " [required] " : " ")
                .Append(status.State.ToString().ToLowerInvariant());
            if (status.Reason is { } reason) block.Append(" (").Append(reason).Append(')');
            block.Append(": ").Append(status.Message);
            if (status.Correction is { } correction) block.AppendLine().Append("    → ").Append(correction);
        }

        _logger.LogWarning("{Summary}", block.ToString());
    }

    // Required propagates from a required or elected node to everything it needs (runs under the gate).
    private void MarkRequired()
    {
        var pending = new Stack<AdapterNode>(_nodes.Where(node => node.Declaration.Required || IsElected(node)));
        var seen = new HashSet<AdapterNode>();
        while (pending.TryPop(out var node))
        {
            if (!seen.Add(node)) continue;
            foreach (var dependency in node.Declaration.Dependencies.Where(static dependency => dependency.Required))
            foreach (var target in ProvidersUnlocked(dependency))
                pending.Push(target);
        }

        foreach (var node in _nodes)
        {
            var wasRequired = node.IsRequired;
            var nowRequired = seen.Contains(node);
            if (wasRequired == nowRequired) continue;
            node.IsRequired = nowRequired;
            var own = node.Own;
            if (nowRequired && own.State == NodeState.Inactive &&
                own.Reason is AdapterReason.NotConfigured or AdapterReason.Disabled)
            {
                node.Set(own with { State = NodeState.Unavailable });
            }
            else if (!nowRequired && own.State == NodeState.Unavailable && !node.RetryLater &&
                     own.Reason is AdapterReason.NotConfigured or AdapterReason.Disabled)
            {
                node.Set(own with { State = NodeState.Inactive });
            }
        }
    }

    private bool IsElected(AdapterNode node)
    {
        var declaration = node.Declaration;
        if (string.IsNullOrWhiteSpace(declaration.Provider)) return false;
        return string.IsNullOrWhiteSpace(declaration.Pillar)
            ? Elections.IsElected(declaration.Provider, declaration.ProviderAliases)
            : Elections.IsElectedFor(declaration.Pillar, declaration.ElectionKey, declaration.Provider, declaration.ProviderAliases);
    }

    private IEnumerable<AdapterNode> ProvidersUnlocked(NodeDependency dependency)
        => dependency.NodeId is { } id
            ? _byId.TryGetValue(id, out var node) ? [node] : []
            : _nodes.Where(node => node.Capabilities.Has(dependency.Capability!));

    // A cycle is a composition failure with the path that closes it (runs under the gate).
    private void RefuseCycle(NodeDeclaration declaration, CapabilityBinding targetCapabilities)
    {
        var path = new List<string> { declaration.Id };
        if (Reaches(declaration.Dependencies, declaration.Id, targetCapabilities, path, new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                $"Node '{declaration.Id}' closes a dependency cycle: {string.Join(" -> ", path)}. "
                + "Remove one of these dependencies.");
        }
    }

    private bool Reaches(
        IEnumerable<NodeDependency> dependencies,
        string target,
        CapabilityBinding targetCapabilities,
        List<string> path,
        HashSet<string> seen)
    {
        foreach (var dependency in dependencies)
        {
            if (dependency.NodeId is { } id && string.Equals(id, target, StringComparison.OrdinalIgnoreCase))
            {
                path.Add(id);
                return true;
            }

            if (dependency.Capability is { } cap && targetCapabilities.Has(cap))
            {
                path.Add(target);
                return true;
            }

            foreach (var next in ProvidersUnlocked(dependency))
            {
                if (string.Equals(next.Id, target, StringComparison.OrdinalIgnoreCase))
                {
                    path.Add(next.Id);
                    return true;
                }

                if (!seen.Add(next.Id)) continue;
                path.Add(next.Id);
                if (Reaches(next.Declaration.Dependencies, target, targetCapabilities, path, seen)) return true;
                path.RemoveAt(path.Count - 1);
            }
        }

        return false;
    }
}
