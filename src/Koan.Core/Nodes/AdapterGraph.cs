using System.Text;
using Koan.Core.Diagnostics;
using Koan.Core.Failures;
using Koan.Core.Observability.Health;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Routes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.Core.Nodes;

/// <summary>
/// The host's one graph of provider sources and its initialization pipeline (core layers 5.2, 5.3 and 8; ARCH-0151
/// §10 and §11). It composes each node as it is declared, runs the tiers on a node one run at a time, moves the node
/// between states, and is the one place a state becomes a fact and a health sample: <c>/health/ready</c>, the runtime
/// facts and the startup report read those.
/// </summary>
/// <remarks>
/// Triggers: startup (the host's starting phase runs every node known then, in the background), first use
/// (<see cref="AdapterNode.Ready"/>), recheck (<see cref="AdapterNode.Recheck"/>) and background retry (a run whose
/// verdict was "could not, for now" runs again after a delay). Readiness counts a node only when it is required.
/// </remarks>
public sealed class AdapterGraph : IDisposable
{
    /// <summary>The health component prefix of a node's sample: <c>node:</c> and the node's id.</summary>
    public const string HealthComponentPrefix = "node:";

    // Background retry: the minimal loop core needs now. C6 replaces ScheduleRetry with AdapterWorker and RetrySchedule.
    private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LastRetry = TimeSpan.FromMinutes(1);

    private readonly IConfiguration? _configuration;
    private readonly IKoanRuntimeFactRecorder? _facts;
    private readonly IHealthAggregator? _health;
    private readonly IServiceDiscoveryCoordinator? _discovery;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stopping = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, AdapterNode> _byId = new(StringComparer.OrdinalIgnoreCase);
    private AdapterNode[] _nodes = [];
    private volatile bool _started;

    /// <summary>Composes a graph over <paramref name="declarations"/>; a dependency cycle fails here.</summary>
    /// <param name="time">The host's clock; every instant and delay the graph uses comes from it.</param>
    /// <param name="declarations">The nodes known at composition.</param>
    /// <param name="configuration">Where credentials are read.</param>
    /// <param name="facts">Where each node's state is recorded as a fact.</param>
    /// <param name="health">Where each node's state is pushed as a health sample.</param>
    /// <param name="discovery">Resolves a route declared <c>auto</c> at reach.</param>
    /// <param name="logger">Where the startup summary and later changes are written.</param>
    public AdapterGraph(
        TimeProvider time,
        IEnumerable<NodeDeclaration>? declarations = null,
        IConfiguration? configuration = null,
        IKoanRuntimeFactRecorder? facts = null,
        IHealthAggregator? health = null,
        IServiceDiscoveryCoordinator? discovery = null,
        ILogger<AdapterGraph>? logger = null)
    {
        Time = time ?? throw new ArgumentNullException(nameof(time));
        _configuration = configuration;
        _facts = facts;
        _health = health;
        _discovery = discovery;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
        foreach (var declaration in declarations ?? []) Declare(declaration);
    }

    /// <summary>The clock the graph reads.</summary>
    public TimeProvider Time { get; }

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
            _byId[declaration.Id] = node;
            Volatile.Write(ref _nodes, [.. _nodes, node]);
            MarkRequired();
        }

        Project(node);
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

    /// <summary>Stops the pipeline: runs in flight are cancelled and no retry is scheduled.</summary>
    internal void Stop()
    {
        if (!_stopping.IsCancellationRequested) _stopping.Cancel();
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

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

    internal async ValueTask AwaitReady(AdapterNode node, CancellationToken ct)
    {
        var status = node.Status;
        if (status.State == NodeState.Inactive || (status.State == NodeState.Unavailable && !node.RetryLater))
            throw new NodeNotReadyException(node.Id, status, waited: null);

        var timeout = node.Declaration.Timeout;
        try
        {
            await Run(node).WaitAsync(timeout, Time, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new NodeNotReadyException(node.Id, node.Status, timeout);
        }

        status = node.Status;
        if (!status.Serves || node.Parent is { Status.Serves: false })
            throw new NodeNotReadyException(node.Id, status, waited: null);
    }

    private AdapterNode Composed(NodeDeclaration declaration, AdapterNode? parent)
    {
        var node = new AdapterNode(this, declaration, parent, Pending("Waiting for its first run."));
        if (Compose(node) is { } verdict) node.Set(StatusOf(verdict, node));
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
            node.Set(new NodeStatus(NodeState.Inactive, AdapterReason.Stopping, "The host is stopping.", null,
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

    // Compose: no I/O. The route, the credential's presence and source. A verdict here holds until a recheck.
    private StepVerdict? Compose(AdapterNode node)
    {
        var declaration = node.Declaration;
        if (declaration.Probe is not null && string.IsNullOrWhiteSpace(node.Route))
        {
            return StepVerdict.CouldNot(AdapterReason.NotConfigured,
                $"No route is configured for '{declaration.Id}', and none was discovered.",
                "Configure the route, or set it to auto to discover it.",
                untilChanged: true);
        }

        if (declaration.Credential.Expected)
        {
            if (declaration.Credential.TryResolve(_configuration, out var secret, out var source))
            {
                node.Credential = secret;
                node.CredentialSource = source;
            }
            else
            {
                var sources = string.Join(", ", declaration.Credential.Sources);
                return StepVerdict.CouldNot(AdapterReason.NotConfigured,
                    $"No credential was found for '{declaration.Id}'.",
                    $"Provide the credential through one of: {sources}.",
                    untilChanged: true);
            }
        }

        return null;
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
        if (steps.Any(static step => step.Tier == InitializationTier.Provision) &&
            !ProvisioningGate.Allows(node.Declaration.ProvisionConsent))
        {
            return StepVerdict.CouldNot(AdapterReason.Misconfigured,
                $"'{node.Id}' needs to create what it uses, and this host may not.",
                ProvisioningGate.Refusal,
                untilChanged: true);
        }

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
                    await Run(target).WaitAsync(node.Declaration.Timeout, Time, stopping).ConfigureAwait(false);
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
            : Nodes.Where(node => node.Declaration.Owner is { } owner && dependency.Capability!.IsAssignableFrom(owner));

    private async Task<StepVerdict?> Reach(AdapterNode node, CancellationToken stopping)
    {
        var declaration = node.Declaration;
        if (declaration.Probe is not { } probe) return null;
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
                    HealthCheckTimeout = declaration.Timeout,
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
            return null;
        }

        var answer = await ProbeResult.Within(probe, route, declaration.Timeout, Time, stopping).ConfigureAwait(false);
        if (answer.Reachable) return null;
        // A refusal proves the server is there; with a credential in hand, the steps that present it decide.
        if (answer.Reason == AdapterReason.Unauthenticated && node.Credential is not null) return null;
        return StepVerdict.CouldNot(answer.Reason!.Value, answer.Message, answer.Correction!,
            untilChanged: answer.Reason is not (AdapterReason.Unreachable or AdapterReason.MissingDependency));
    }

    private async Task<StepVerdict> RunStep(AdapterNode node, IInitializationStep step, CancellationToken stopping)
    {
        var timeout = node.Declaration.Timeout;
        using var deadline = new CancellationTokenSource(timeout, Time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stopping, deadline.Token);
        try
        {
            return await step.Run(node, linked.Token).AsTask().WaitAsync(timeout, Time, stopping).ConfigureAwait(false);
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
            return StepVerdict.CouldNot(probe.Reason!.Value, $"Step '{step.Id}': {probe.Message}", probe.Correction!);
        }
    }

    // Only the pipeline moves a node: the verdict becomes the node's state, the state is projected, and the change
    // reaches the nodes that depend on it.
    private void Swap(AdapterNode node, StepVerdict verdict)
    {
        var before = node.Status;
        var status = StatusOf(verdict, node);
        node.RetryLater = verdict.RetryLater;
        node.Attempts = verdict.RetryLater ? node.Attempts + 1 : 0;
        node.Set(status);
        if (node.Parent is not null) return;

        Project(node);
        if (_started && before.State != status.State)
        {
            if (status.Serves)
                _logger.LogInformation("Node {Node} is {State}.", node.Id, status.State);
            else if (status.State == NodeState.Unavailable && before.State != NodeState.Pending)
                _logger.LogWarning("Node {Node} is {State} ({Reason}): {Message} {Correction}", node.Id, status.State,
                    status.Reason, status.Message, status.Correction);
        }

        if (verdict.RetryLater && verdict.Reason != AdapterReason.MissingDependency) ScheduleRetry(node);
        if (before.Serves != status.Serves) Propagate(node, status.Serves);
    }

    private void Propagate(AdapterNode changed, bool serves)
    {
        foreach (var dependent in Nodes)
        {
            if (!Targets(dependent).Any(target => ReferenceEquals(target.Node, changed))) continue;
            if (serves && !dependent.Status.Serves && dependent.Status.Reason == AdapterReason.MissingDependency)
                _ = Run(dependent);
            else if (!serves && dependent.Status.Serves)
                _ = Run(dependent);
        }
    }

    // The seam C6 replaces with AdapterWorker and RetrySchedule: one delayed run, doubling up to a minute.
    private void ScheduleRetry(AdapterNode node)
    {
        if (_stopping.IsCancellationRequested) return;
        var delay = TimeSpan.FromTicks(Math.Min(LastRetry.Ticks,
            FirstRetry.Ticks * (1L << Math.Min(node.Attempts - 1, 10))));
        _ = Retry(node, delay);
    }

    private async Task Retry(AdapterNode node, TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay, Time, _stopping.Token).ConfigureAwait(false);
            if (node.RetryLater && !node.Status.Serves) await Run(node).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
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

    // The one projection: a node's state as a runtime fact and as a health sample.
    private void Project(AdapterNode node)
    {
        var status = node.Status;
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

        if (_health is null) return;
        var facts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["state"] = state,
            ["required"] = node.Required ? "true" : "false",
            ["critical"] = node.Required ? "true" : "false"
        };
        if (reason is not null) facts["reason"] = reason;
        if (status.Correction is not null) facts["correction"] = status.Correction;
        _health.Push(HealthComponentPrefix + node.Id,
            status.State switch
            {
                NodeState.Ready or NodeState.Inactive => HealthStatus.Healthy,
                NodeState.Degraded => HealthStatus.Degraded,
                NodeState.Pending => node.Required ? HealthStatus.Unhealthy : HealthStatus.Unknown,
                _ => node.Required ? HealthStatus.Unhealthy : HealthStatus.Degraded
            },
            status.Message,
            facts: facts);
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
            : _nodes.Where(node => node.Declaration.Owner is { } owner && dependency.Capability!.IsAssignableFrom(owner));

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
