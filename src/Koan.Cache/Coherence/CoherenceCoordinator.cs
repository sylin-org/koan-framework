using Koan.Cache.Abstractions.Coherence;
using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Options;
using Koan.Cache.Topology;
using Koan.Communication.Signals;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using CommunicationNode = Koan.Communication.Infrastructure.Constants.Node;

namespace Koan.Cache.Coherence;

/// <summary>
/// Owns the Cache meaning of peer invalidation (cache layer 7). Communication carries one best-effort signal to every
/// active node; Cache filters the writer and evicts only the receiving node's L1. L1 TTL remains the correctness bound.
/// </summary>
/// <remarks>
/// Coherence is on when the topology has a distributed tier and <see cref="CoherenceMode"/> is not <c>Disabled</c>.
/// Then the <c>cache</c> node, which this coordinator declares, stands on the communication node that carries
/// <c>FrameworkBroadcasts</c>: a required dependency under <c>Required</c>, an optional one under <c>AutoDetect</c>.
/// When only the in-process broadcaster is elected there is nothing to stand on: under <c>Required</c> the cache node is
/// unavailable with the correction, under <c>AutoDetect</c> it is degraded, each node's L1 bounded by its TTL only. The
/// cache asks Communication what carries its broadcasts; it never decides whether a transport carries them.
/// <para>A move of the distributed store's generation is broadcast too, so a peer drops the records written below it
/// without first reading the generation record.</para>
/// </remarks>
internal sealed class CoherenceCoordinator
    : IHostedService, IHandleFrameworkBroadcast<CacheInvalidationSignal>, IHandleFrameworkBroadcast<CacheGenerationSignal>
{
    private const string Correction =
        "Reference a node-broadcast provider such as Koan.Communication.Connector.Redis or " +
        "Koan.Communication.Connector.RabbitMq, or set Koan:Cache:CoherenceMode to AutoDetect or Disabled.";

    private readonly NodeIdProvider _nodeIdProvider;
    private readonly LayeredCache _layered;
    private readonly IFrameworkSignalPublisher _signals;
    private readonly CoherenceMode _mode;
    private readonly ILogger<CoherenceCoordinator> _logger;
    private readonly bool _on;
    private bool _active;

    public CoherenceCoordinator(
        NodeIdProvider nodeIdProvider,
        LayeredCache layered,
        IFrameworkSignalPublisher signals,
        IOptionsMonitor<CacheOptions> options,
        AdapterGraph graph,
        IServiceProvider services,
        ILogger<CoherenceCoordinator> logger)
    {
        _nodeIdProvider = nodeIdProvider;
        _layered = layered;
        _signals = signals;
        _logger = logger;
        _mode = options.CurrentValue.CoherenceMode;
        _on = _mode != CoherenceMode.Disabled && layered.Topology.IsLayered;
        // The graph is composed before Communication elects its routes, so the cache node is declared here, where the
        // carrier is known; a declaration after startup runs at once.
        graph.Declare(CacheNode.Declare(services, Carrier(), Gap()));
    }

    public Guid NodeId => _nodeIdProvider.NodeId;
    public bool IsActive => _active;
    public string ProviderId => _signals.BroadcastProviderId;
    public string Assurance => _signals.BroadcastAssurance;

    public Task StartAsync(CancellationToken ct)
    {
        if (!_on)
        {
            _logger.LogInformation(
                "Koan Cache coherence: off (mode={Mode}, L1={Local}, L2={Remote}).",
                _mode, _layered.Topology.Local?.Name ?? "none", _layered.Topology.Remote?.Name ?? "none");
            return Task.CompletedTask;
        }

        _active = true;
        _layered.RemoteGenerationMoved += BroadcastGeneration;
        _logger.LogInformation(
            "Koan Cache coherence: active, provider={Provider}, assurance={Assurance}, receiver=L1-only, safety=L1-TTL.",
            ProviderId, Assurance);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        _active = false;
        _layered.RemoteGenerationMoved -= BroadcastGeneration;
        return Task.CompletedTask;
    }

    public ValueTask BroadcastEvict(CacheKey key, CancellationToken ct)
    {
        if (!_active || ct.IsCancellationRequested) return ValueTask.CompletedTask;
        if (!_signals.TryBroadcast(new CacheInvalidationSignal(key.Value, NodeId)))
        {
            _logger.LogDebug(
                "Koan Cache could not enqueue peer invalidation for {Key}; L1 TTL remains the staleness bound.",
                key.Value);
        }

        return ValueTask.CompletedTask;
    }

    public async ValueTask Handle(CacheInvalidationSignal signal, CancellationToken ct)
    {
        if (!_active || signal.OriginNodeId == NodeId || string.IsNullOrWhiteSpace(signal.Key)) return;

        try
        {
            await _layered.EvictLocal(new CacheKey(signal.Key), ct).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _logger.LogWarning(
                error,
                "Koan Cache could not apply peer invalidation for {Key}; L1 TTL remains the staleness bound.",
                signal.Key);
        }
    }

    public async ValueTask Handle(CacheGenerationSignal signal, CancellationToken ct)
    {
        if (!_active || signal.OriginNodeId == NodeId) return;

        try
        {
            await _layered.ObserveRemote(signal.Store, signal.Generation, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning(
                error,
                "Koan Cache could not verify the generation move of store '{Store}'; this node adopts it when it reads the record.",
                signal.Store);
        }
    }

    private void BroadcastGeneration(string store, long generation)
    {
        if (_active && !_signals.TryBroadcast(new CacheGenerationSignal(store, generation, NodeId)))
        {
            _logger.LogDebug(
                "Koan Cache could not enqueue the generation move of store '{Store}'; a peer adopts it when it reads the record.",
                store);
        }
    }

    // The communication node a peer invalidation travels through, when one carries it beyond this process.
    private NodeDependency? Carrier()
        => _on && !_signals.BroadcastIsBuiltIn
            ? NodeDependency.On(CommunicationNode.IdFor(_signals.BroadcastProviderId), required: _mode == CoherenceMode.Required)
            : null;

    // What the cache node is when coherence is on and only the in-process broadcaster is elected.
    private StepVerdict? Gap()
    {
        if (!_on || !_signals.BroadcastIsBuiltIn) return null;
        return _mode == CoherenceMode.Required
            ? StepVerdict.CouldNot(AdapterReason.MissingDependency,
                "Cache coherence is Required for a layered topology, but Communication elected only its process-local " +
                "FrameworkBroadcasts provider.",
                Correction, untilChanged: true)
            : StepVerdict.Degraded(AdapterReason.MissingDependency,
                "No provider carries cache invalidations to other nodes: each node's L1 is bounded by its TTL only.",
                Correction);
    }
}

internal readonly record struct CacheInvalidationSignal(
    string Key,
    Guid OriginNodeId)
    : IFrameworkBroadcast<CacheInvalidationSignal>
{
    public static string ContractId => "koan.cache.peer-invalidation@1";
}

/// <summary>The distributed store <paramref name="Store"/> moved its generation to <paramref name="Generation"/>.</summary>
internal readonly record struct CacheGenerationSignal(
    string Store,
    long Generation,
    Guid OriginNodeId)
    : IFrameworkBroadcast<CacheGenerationSignal>
{
    public static string ContractId => "koan.cache.generation@1";
}
