using System.Collections.Concurrent;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Data.Abstractions.Sources;
using Microsoft.Extensions.Options;

namespace Koan.Data.Core.Readiness;

/// <summary>
/// A data source's node in the host's graph, and a child node per target it serves (a table, a container, a database):
/// the target's shape is checked, or created and checked, once by the child's run, and every caller that arrives while
/// it runs shares it. A proven target answers its next use with one read; one that could not be proven for now is run
/// again on its next use; one whose change was rolled back is forgotten and proven again. Children are bounded by
/// <see cref="DataRuntimeOptions.ReadinessCacheEntries"/>, least recently used first.
/// </summary>
public sealed class DataSourceNodes
{
    private readonly AdapterGraph _graph;
    private readonly Routing.DataProviderCatalog? _providers;
    private readonly int _capacity;
    // A host has few routes; the hot path finds its source here without the graph's gate.
    private readonly ConcurrentDictionary<string, AdapterNode> _sources = new(StringComparer.Ordinal);

    public DataSourceNodes(
        AdapterGraph graph,
        IOptions<DataRuntimeOptions>? options = null,
        Routing.DataProviderCatalog? providers = null)
    {
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        _providers = providers;
        _capacity = options?.Value.ReadinessCacheEntries ?? new DataRuntimeOptions().ReadinessCacheEntries;
        if (_capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), _capacity,
                "Data Runtime ReadinessCacheEntries must be greater than zero.");
    }

    /// <summary>
    /// The source's node, <c>data:{adapter}:{source}:{route}</c>: one per route a source resolves. Its profile carries the
    /// store's name grammar (<c>AdapterProfile.Names</c>), which a source binding issues its names under.
    /// </summary>
    public AdapterNode Source(DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return _sources.GetOrAdd(plan.RouteIdentity, static (_, state) => state.Graph.Declare(
            new NodeDeclaration(SourceId(state.Plan), "data")
            {
                ChildCapacity = state.Capacity,
                Profile = new AdapterProfile { Names = state.Providers?.Find(state.Plan.Adapter)?.Names ?? NameGrammar.Unbounded }
            }),
            (Graph: _graph, Plan: plan, Capacity: _capacity, Providers: _providers));
    }

    /// <summary>Declares the stable dependency node for whichever physical route Data elected.</summary>
    internal AdapterNode DeclareDefault(DataSourcePlan plan)
        => _graph.Declare(new NodeDeclaration(DefaultNodeId, "data")
        {
            Owner = new DefaultSource(),
            Dependencies = [NodeDependency.On(Source(plan).Id)]
        });

    internal void RebindDefault(AdapterNode source)
        => _graph.Rebind(_graph.Node(DefaultNodeId), NodeDependency.On(source.Id));

    internal bool TryRebindDefault(AdapterNode source)
    {
        if (!_graph.TryGetNode(DefaultNodeId, out var node)) return false;
        _graph.Rebind(node, NodeDependency.On(source.Id));
        return true;
    }

    private const string DefaultNodeId = "data:default";

    private sealed class DefaultSource : IDataDefaultSource;

    /// <summary>
    /// Returns once <paramref name="target"/> serves: its shape validated by <paramref name="validate"/>, or, with
    /// <paramref name="provision"/>, created where missing and then validated. Throws what the failing step threw.
    /// </summary>
    /// <param name="plan">The source.</param>
    /// <param name="target">The target's identity within the source.</param>
    /// <param name="validate">Checks the target's shape and changes nothing; throws a corrective error when it does
    /// not serve.</param>
    /// <param name="provision">Creates what is missing, asking <see cref="ProvisioningGate"/> before it does; null on
    /// a source that may not change its shape.</param>
    /// <param name="ct">Ends this caller's wait only; the run goes on for the others.</param>
    public ValueTask Ready(
        DataSourcePlan plan,
        string target,
        Func<CancellationToken, Task> validate,
        Func<CancellationToken, Task>? provision = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        ArgumentNullException.ThrowIfNull(validate);
        if (provision is null) plan.Demand(DataOperationEffect.Read, "source shape validation");
        else plan.Demand(DataOperationEffect.SchemaOrAdmin, "source provisioning");

        var node = Source(plan).Child(target, id => new NodeDeclaration(id, "data")
        {
            Steps = provision is null
                ? [new Step(InitializationTier.Validate, "data.validate", validate)]
                : [new Step(InitializationTier.Provision, "data.provision", provision),
                   new Step(InitializationTier.Verify, "data.validate", validate)]
        });
        return node.Ready(ct);
    }

    /// <summary>Forgets <paramref name="target"/>: its shape is proven again on its next use (a rolled-back change).</summary>
    public void Forget(DataSourcePlan plan, string target)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        if (_sources.TryGetValue(plan.RouteIdentity, out var source)) source.Forget(target);
    }

    private static string SourceId(DataSourcePlan plan) =>
        $"data:{plan.Adapter}:{plan.Source}:{plan.RouteIdentity[..Math.Min(12, plan.RouteIdentity.Length)]}";

    private sealed class Step(InitializationTier tier, string id, Func<CancellationToken, Task> work) : IInitializationStep
    {
        public InitializationTier Tier => tier;
        public int Order => 0;
        public string Id => id;

        public async ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
        {
            await work(ct).ConfigureAwait(false);
            return StepVerdict.Fine;
        }
    }
}
