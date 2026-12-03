using System.Collections.Concurrent;
using System.Text;
using Koan.Core.Capabilities;
using Koan.Core.Diagnostics;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Observability.Health;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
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
/// between states, and is the one place a state becomes a fact and a health sample. A node's health sample is a view
/// of its status, read when a snapshot is taken (<see cref="IHealthSource"/>); its fact is recorded in the step that
/// makes the state visible, because the fact store's envelope counts changes.
/// </summary>
/// <remarks>
/// Triggers: startup (the host's starting phase runs every node known then, in the background), first use
/// (<see cref="AdapterNode.Ready"/>), recheck (<see cref="AdapterNode.Recheck"/>) and background retry (a run whose
/// verdict was "could not, for now" runs again after a delay). Readiness counts a node only when it is required.
/// </remarks>
public sealed class AdapterGraph : IDisposable, IHealthSource
{
    /// <summary>The health component prefix of a node's sample: <c>node:</c> and the node's id.</summary>
    public const string HealthComponentPrefix = "node:";

    // Background retry: a node whose run could not finish for now runs again on this schedule, on the retry worker.
    private static readonly RetrySchedule Retry = new() { FirstDelay = TimeSpan.FromSeconds(2), MaxDelay = TimeSpan.FromMinutes(1) };

    private readonly IConfiguration? _configuration;
    private readonly IKoanRuntimeFactRecorder? _facts;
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

    /// <summary>Composes a graph over <paramref name="declarations"/>; a dependency cycle fails here.</summary>
    /// <param name="time">The host's clock; every instant and delay the graph uses comes from it.</param>
    /// <param name="declarations">The nodes known at composition.</param>
    /// <param name="configuration">Where credentials are read.</param>
    /// <param name="facts">Where each node's state is recorded as a fact.</param>
    /// <param name="discovery">Resolves a route declared <c>auto</c> at reach.</param>
    /// <param name="logger">Where the startup summary and later changes are written.</param>
    /// <param name="environment">The host's environment, which decides what the host may do (core layer 7); a graph
    /// composed without one is judged as Production.</param>
    public AdapterGraph(
        TimeProvider time,
        IEnumerable<NodeDeclaration>? declarations = null,
        IConfiguration? configuration = null,
        IKoanRuntimeFactRecorder? facts = null,
        IServiceDiscoveryCoordinator? discovery = null,
        ILogger<AdapterGraph>? logger = null,
        IHostEnvironment? environment = null)
    {
        Time = time ?? throw new ArgumentNullException(nameof(time));
        Environment = environment;
        _configuration = configuration;
        _facts = facts;
        _discovery = discovery;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
        _retries = new Retries(this);
        foreach (var declaration in declarations ?? []) Declare(declaration);
    }

    /// <summary>The clock the graph reads.</summary>
    public TimeProvider Time { get; }

    /// <summary>The environment of the host the graph belongs to; null when it was composed without one.</summary>
    internal IHostEnvironment? Environment { get; }

    /// <summary>The host's own <c>Koan:AllowMagicInProduction</c>; false when the graph has no configuration.</summary>
    internal bool AllowsMagicInProduction
        => _configuration is not null && Koan.Core.Configuration.Read(
            _configuration, Infrastructure.Constants.Configuration.Koan.AllowMagicInProduction, false);

    /// <summary>The nodes of the graph, by dense number (children are not listed: they belong to their parent).</summary>
    public IReadOnlyList<AdapterNode> Nodes => Volatile.Read(ref _nodes);

    /// <summary>Whether every required node serves.</summary>
    public bool IsReady => Nodes.All(static node => !node.Required || node.Status.Serves);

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
            RefuseCycle(declaration);
            node = Composed(declaration, parent: null);
            Project(node, node.Status);
            _byId[declaration.Id] = node;
            Volatile.Write(ref _nodes, [.. _nodes, node]);
            MarkRequired();
        }

        if (_started && node.Status.State == NodeState.Pending) _ = Run(node);
        return node;
    }

    internal AdapterNode DeclareChild(AdapterNode parent, NodeDeclaration declaration) => Composed(declaration, parent);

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

    internal async ValueTask AwaitReady(AdapterNode node, CancellationToken ct)
    {
        var status = node.Status;
        if (status.State == NodeState.Inactive || (status.State == NodeState.Unavailable && !node.RetryLater))
            throw NotReady(node, status);

        var timeout = node.Declaration.Profile.Timeout;
        try
        {
            await Run(node).WaitAsync(timeout, Time, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new NodeNotReadyException(node.Id, node.Status, timeout);
        }

        status = node.Status;
        if (!status.Serves) throw NotReady(node, status);
        if (node.Parent is { Status.Serves: false } parent) throw NotReady(parent, parent.Status);
    }

    // The failing step's own exception when the run failed by one, otherwise the node's reason and correction.
    private static Exception NotReady(AdapterNode node, NodeStatus status)
    {
        node.Failure?.Throw();
        return new NodeNotReadyException(node.Id, status, waited: null);
    }

    private AdapterNode Composed(NodeDeclaration declaration, AdapterNode? parent)
    {
        var node = new AdapterNode(this, declaration, parent, Pending("Waiting for its first run."));
        if (Compose(node) is { } verdict)
        {
            var status = StatusOf(verdict, node);
            node.Set(status, status);
        }

        return node;
    }

    private async Task Execute(AdapterNode node, TaskCompletionSource done)
    {
        try
        {
            await Task.Yield();
            var verdict = await Initialize(node, _stopping.Token).ConfigureAwait(false);
            Swap(node, verdict);
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            Moved(node, new NodeStatus(NodeState.Inactive, AdapterReason.Stopping, "The host is stopping.", null,
                Time.GetUtcNow()));
        }
        catch (Exception error)
        {
            var probe = ProbeResult.From(error, "See the node's log for the failure, and recheck it once fixed.");
            Swap(node, StepVerdict.CouldNot(probe.Reason!.Value, probe.Message, probe.Correction!));
        }
        finally
        {
            lock (node.Gate) node.Running = null;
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
            else if (credential.Need == CredentialNeed.Required)
            {
                var sources = string.Join(", ", credential.Sources);
                return StepVerdict.CouldNot(AdapterReason.NotConfigured,
                    $"No credential was found for '{declaration.Id}'.",
                    $"Provide the credential through one of: {sources}.",
                    untilChanged: true);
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
        if (string.IsNullOrWhiteSpace(route) || string.Equals(route, "auto", StringComparison.OrdinalIgnoreCase)) return null;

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
        foreach (var step in steps)
        {
            var verdict = await RunStep(node, step, stopping).ConfigureAwait(false);
            if (verdict.State == NodeState.Unavailable) return verdict;
            if (verdict.State == NodeState.Degraded) degraded ??= verdict;
        }

        return degraded ?? StepVerdict.Fine;
    }

    private async Task<StepVerdict?> Dependencies(AdapterNode node, CancellationToken stopping)
    {
        StepVerdict? degraded = null;
        var needs = Targets(node);
        if (node.Parent is { } parent) needs.Insert(0, (parent, true));
        foreach (var (target, required) in needs)
        {
            if (target is null)
            {
                return StepVerdict.CouldNot(AdapterReason.MissingDependency,
                    $"'{node.Id}' needs something no node in this host provides.",
                    "Reference and configure the package that provides it.",
                    untilChanged: true);
            }

            if (!target.Status.Serves && target.Status.State != NodeState.Inactive)
            {
                try
                {
                    await Run(target).WaitAsync(node.Declaration.Profile.Timeout, Time, stopping).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    // Still running: the dependency is reported as it stands.
                }
            }

            var status = target.Status;
            if (status.Serves) continue;
            var waiting = $"Waiting on '{target.Id}', which is {status.State.ToString().ToLowerInvariant()}"
                          + (status.Reason is { } reason ? $" ({reason})." : ".");
            var correction = status.Correction ?? $"Make '{target.Id}' ready.";
            if (required) return StepVerdict.CouldNot(AdapterReason.MissingDependency, waiting, correction);
            degraded ??= StepVerdict.Degraded(AdapterReason.MissingDependency, waiting, correction);
        }

        return degraded;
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

    private IEnumerable<AdapterNode> Providers(NodeDependency dependency)
        => dependency.NodeId is { } id
            ? TryGetNode(id, out var node) ? [node] : []
            : Nodes.Where(node => node.Capabilities.Has(dependency.Capability!));

    private async Task<StepVerdict?> Reach(AdapterNode node, CancellationToken stopping)
    {
        var declaration = node.Declaration;
        if (node.Capabilities.Get<IAdapterProbe>() is not { } probe) return null;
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
                declaration.DiscoveryService ?? node.Id,
                new DiscoveryContext
                {
                    OrchestrationMode = KoanEnv.OrchestrationMode,
                    Configuration = _configuration!,
                    HealthCheckTimeout = declaration.Profile.Timeout,
                    Time = Time
                },
                stopping).ConfigureAwait(false);
            if (!found.IsSuccessful || string.IsNullOrWhiteSpace(found.ServiceUrl))
            {
                return StepVerdict.CouldNot(found.Probe?.Reason ?? AdapterReason.Unreachable,
                    found.ErrorMessage ?? $"Discovery found no route for '{node.Id}'.",
                    found.Correction ?? "Start the service where discovery looks, or configure the route.");
            }

            node.Resolve(found.ServiceUrl);
            return BindHttp(node);
        }

        var answer = await ProbeResult.Within(probe, route, declaration.Profile.Timeout, Time, stopping).ConfigureAwait(false);
        if (answer.Reachable) return null;
        // A refusal proves the server is there; with a credential in hand, the steps that present it decide.
        if (answer.Reason == AdapterReason.Unauthenticated && node.Credential is not null) return null;
        return StepVerdict.CouldNot(answer.Reason!.Value, answer.Message, answer.Correction!,
            untilChanged: answer.Reason is not (AdapterReason.Unreachable or AdapterReason.MissingDependency));
    }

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

    // Only the pipeline moves a node: the verdict becomes the node's state, the state is projected, and the change
    // reaches the nodes that depend on it.
    private void Swap(AdapterNode node, StepVerdict verdict)
    {
        node.RetryLater = verdict.RetryLater;
        node.Attempts = verdict.RetryLater ? node.Attempts + 1 : 0;
        node.Failure = verdict.Error;
        Moved(node, StatusOf(verdict, node));
        if (node.Parent is null && verdict.RetryLater && verdict.Reason != AdapterReason.MissingDependency) Due(node);
    }

    // A node's new state: a run's verdict, or what its worker reports. A child's reaches its parent before it shows; a
    // graph node's is projected before it shows, then logged when it changes, and reaches its dependents.
    internal void Moved(AdapterNode node, NodeStatus moved)
    {
        if (node.Parent is { } parent)
        {
            lock (node.Moving)
            {
                Reflect(parent, node.Id, moved);
                node.Set(moved, moved);
            }

            return;
        }

        NodeStatus before, after;
        lock (node.Moving)
        {
            before = node.Status;
            after = Shown(node, moved);
            Project(node, after);
            node.Set(moved, after);
        }

        if (_started && before.State != after.State)
        {
            if (after.Serves)
                _logger.LogInformation("Node {Node} is {State}.", node.Id, after.State);
            else if (after.State == NodeState.Unavailable && before.State != NodeState.Pending)
                _logger.LogWarning("Node {Node} is {State} ({Reason}): {Message} {Correction}", node.Id, after.State,
                    after.Reason, after.Message, after.Correction);
        }

        if (before.Serves != after.Serves) Propagate(node, after.Serves);
    }

    // The one rule for a node with children: while one or more children are unavailable, a node that is itself ready
    // shows as degraded, with the first of them (by id) for reason, message and correction. Children are not
    // projected one by one; their parent's state carries them.
    private static NodeStatus Shown(AdapterNode node, NodeStatus own)
    {
        if (own.State != NodeState.Ready || node.FailingChildren.IsEmpty) return own;

        var failing = node.FailingChildren.ToArray();
        var (id, first) = failing.MinBy(static pair => pair.Key, StringComparer.Ordinal);
        var count = failing.Length == 1 ? "One of its targets cannot serve" : $"{failing.Length} of its targets cannot serve";
        return new NodeStatus(NodeState.Degraded, first.Reason, $"{count}; '{id}': {first.Message}", first.Correction,
            first.At);
    }

    private void Reflect(AdapterNode parent, string childId, NodeStatus status)
    {
        Reshow(parent, () =>
        {
            if (status.State != NodeState.Unavailable) return parent.FailingChildren.TryRemove(childId, out _);
            parent.FailingChildren[childId] = status;
            // An evicted child keeps no record past the bound; the parent stays degraded by the rest.
            while (parent.FailingChildren.Count > parent.Declaration.ChildCapacity &&
                   parent.FailingChildren.Keys.FirstOrDefault(key => key != childId) is { } stale)
                parent.FailingChildren.TryRemove(stale, out _);
            return true;
        });
    }

    internal void Forgot(AdapterNode parent, string childId)
        => Reshow(parent, () => parent.FailingChildren.TryRemove(childId, out _));

    // A change to a node's failing children, and what it shows after it: projected before it shows, as in Moved.
    private void Reshow(AdapterNode node, Func<bool> change)
    {
        NodeStatus before, after;
        lock (node.Moving)
        {
            if (!change()) return;
            before = node.Status;
            after = Shown(node, node.Own);
            if (ReferenceEquals(before, after)) return;
            if (node.Parent is null) Project(node, after);
            node.Set(node.Own, after);
        }

        if (node.Parent is not null) return;
        if (_started && before.State != after.State)
            _logger.LogWarning("Node {Node} is {State} ({Reason}): {Message} {Correction}", node.Id, after.State,
                after.Reason, after.Message, after.Correction);
        if (before.Serves != after.Serves) Propagate(node, after.Serves);
    }

    private void Propagate(AdapterNode changed, bool serves)
    {
        if (_stopping.IsCancellationRequested) return;
        foreach (var dependent in Nodes)
        {
            if (!Targets(dependent).Any(target => ReferenceEquals(target.Node, changed))) continue;
            if (serves && !dependent.Status.Serves && dependent.Status.Reason == AdapterReason.MissingDependency)
                _ = Run(dependent);
            else if (!serves && dependent.Status.Serves)
                _ = Run(dependent);
        }
    }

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

                    if (Interlocked.CompareExchange(ref node.RetryAt, 0, at) == at && node.RetryLater && !node.Status.Serves)
                        _ = graph.Run(node);
                }

                using var cycle = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                var delay = next == long.MaxValue ? Timeout.InfiniteTimeSpan : TimeSpan.FromTicks(next - now);
                await Task.WhenAny(_due.WaitAsync(cycle.Token), Task.Delay(delay, Time, cycle.Token)).ConfigureAwait(false);
                cycle.Cancel();
            }
        }
    }

    private NodeStatus StatusOf(StepVerdict verdict, AdapterNode node)
    {
        if (verdict.State == NodeState.Ready)
            return new NodeStatus(NodeState.Ready, null, "Ready.", null, Time.GetUtcNow());
        // Not configured, on a node nobody requires, is not in use: inactive, not a failure.
        var state = verdict.State == NodeState.Unavailable && !verdict.RetryLater && !node.Required &&
                    verdict.Reason == AdapterReason.NotConfigured
            ? NodeState.Inactive
            : verdict.State;
        return new NodeStatus(state, verdict.Reason, verdict.Message, verdict.Correction, Time.GetUtcNow());
    }

    private NodeStatus Pending(string message) => new(NodeState.Pending, null, message, null, Time.GetUtcNow());

    // The one stored copy of a node's state: its runtime fact. The fact store's envelope counts changes (its Sequence,
    // which /.well-known/Koan/facts and koan://facts carry), so it takes a record, not a view; it is recorded in the
    // step that makes the state visible, under the node's Moving, before the state shows.
    private void Project(AdapterNode node, NodeStatus status)
    {
        var state = status.State.ToString().ToLowerInvariant();
        var reason = status.Reason?.ToString();
        _facts?.Record(new KoanFactDescriptor(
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
            ObservedAtUtc: status.At));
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

    // Required propagates from a required node to everything it needs (runs under the gate).
    private void MarkRequired()
    {
        var pending = new Stack<AdapterNode>(_nodes.Where(static node => node.Declaration.Required));
        var seen = new HashSet<AdapterNode>();
        while (pending.TryPop(out var node))
        {
            if (!seen.Add(node)) continue;
            node.IsRequired = true;
            foreach (var dependency in node.Declaration.Dependencies.Where(static dependency => dependency.Required))
            foreach (var target in ProvidersUnlocked(dependency))
                pending.Push(target);
        }
    }

    private IEnumerable<AdapterNode> ProvidersUnlocked(NodeDependency dependency)
        => dependency.NodeId is { } id
            ? _byId.TryGetValue(id, out var node) ? [node] : []
            : _nodes.Where(node => node.Capabilities.Has(dependency.Capability!));

    // A cycle is a composition failure with the path that closes it (runs under the gate).
    private void RefuseCycle(NodeDeclaration declaration)
    {
        var path = new List<string> { declaration.Id };
        if (Reaches(declaration.Dependencies, declaration.Id, path, new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                $"Node '{declaration.Id}' closes a dependency cycle: {string.Join(" -> ", path)}. "
                + "Remove one of these dependencies.");
        }
    }

    private bool Reaches(IEnumerable<NodeDependency> dependencies, string target, List<string> path, HashSet<string> seen)
    {
        foreach (var dependency in dependencies)
        {
            if (dependency.NodeId is { } id && string.Equals(id, target, StringComparison.OrdinalIgnoreCase))
            {
                path.Add(id);
                return true;
            }

            foreach (var next in ProvidersUnlocked(dependency))
            {
                if (!seen.Add(next.Id)) continue;
                path.Add(next.Id);
                if (Reaches(next.Declaration.Dependencies, target, path, seen)) return true;
                path.RemoveAt(path.Count - 1);
            }
        }

        return false;
    }
}
