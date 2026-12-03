using Koan.Core.Failures;
using Koan.Core.Nodes;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Cache.Topology;

/// <summary>
/// The pillar's node in the host's graph (cache layer 7): required, so host readiness counts it. Its run adds a node
/// under it for each elected store that has something to reach, so a store that cannot serve shows here as degraded
/// with its reason, and the host stays ready. A provider pin that elects nothing makes it unavailable until the
/// configuration changes. With coherence on, it stands on the communication node that carries peer invalidations
/// (<c>CoherenceCoordinator</c>, which declares it). Health and facts read it from the graph.
/// </summary>
internal static class CacheNode
{
    public const string Id = "cache";

    /// <param name="services">Where the layer is resolved when the node runs.</param>
    /// <param name="carrier">The communication node peer invalidations travel through; null when none is needed.</param>
    /// <param name="gap">What the node is when coherence needs a carrier and none exists; null otherwise.</param>
    public static NodeDeclaration Declare(IServiceProvider services, NodeDependency? carrier, StepVerdict? gap)
        => new(Id, Id)
        {
            Required = true,
            Dependencies = carrier is { } needed ? [needed] : [],
            Steps = gap is { } verdict ? [new Stores(services), new Coherence(verdict)] : [new Stores(services)]
        };

    private sealed class Stores(IServiceProvider services) : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Validate;

        public int Order => 0;

        public string Id => "cache.stores";

        public async ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
        {
            var layered = services.GetRequiredService<LayeredCache>();
            await layered.Attach(node, ct).ConfigureAwait(false);
            return layered.Topology.Misconfiguration is { } wrong
                ? StepVerdict.CouldNot(AdapterReason.Misconfigured, wrong.Message, wrong.Correction, untilChanged: true)
                : StepVerdict.Fine;
        }
    }

    private sealed class Coherence(StepVerdict gap) : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Validate;

        public int Order => 1;

        public string Id => "cache.coherence";

        public ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct) => ValueTask.FromResult(gap);
    }
}
