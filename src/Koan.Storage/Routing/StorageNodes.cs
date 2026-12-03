using Koan.Core.Concurrency;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Storage.Abstractions;

namespace Koan.Storage.Routing;

/// <summary>
/// The stores a profile elects, as nodes in the host's graph (ARCH-0151, storage layers 7 and 8): each store declares
/// its node, and an elected one is required. Provisioning step P1 runs here, per container on first write, with its
/// verdict held on the store's node.
/// </summary>
internal sealed class StorageNodes(AdapterGraph graph, Catalogue.StorageCatalogue? catalogue = null)
{
    // Containers a node remembers as present before the least recently used is asked about again.
    private const int ContainerCapacity = 1024;

    /// <summary>The host's graph.</summary>
    public AdapterGraph Graph => graph;

    /// <summary>The node of <paramref name="store"/>, declared required on first ask.</summary>
    public AdapterNode Elect(IBlobStore store)
    {
        var node = store.Node with { Required = true };
        return graph.Declare(catalogue is null ? node : node with { Steps = [.. node.Steps, new Catalogued(catalogue)] });
    }

    // Verify, on every elected store's node while the catalogue is kept: the containers being rebuilt, whose listings
    // come from the store, or forward-only for a store that cannot be listed. The store serves fully meanwhile, so the
    // node stays Ready and shows the message.
    private sealed class Catalogued(Catalogue.StorageCatalogue catalogue) : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Verify;
        public int Order => 100;
        public string Id => "storage:catalogue";

        public ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
            => ValueTask.FromResult(catalogue.Note(node.Id, node.Declaration.Owner) is { } note ? StepVerdict.FineWith(note) : StepVerdict.Fine);
    }

    /// <summary>
    /// Step P1 for <paramref name="container"/> on <paramref name="node"/>'s store: nothing when the store has no
    /// separate containers or the container is known; otherwise the store is asked whether it exists, and a missing
    /// one is created only when <see cref="ProvisioningGate"/> allows. A container that exists is held; a failure is
    /// not, so the next write asks again.
    /// </summary>
    public ValueTask Provision(AdapterNode node, ContainerName container, CancellationToken ct)
    {
        if (node.Capabilities.Get<IContainerProvisioning>() is not { } store) return ValueTask.CompletedTask;
        var verdicts = node.Slot(static _ => new ContainerVerdicts());
        return verdicts.Present(graph, node, store, container, ct);
    }

    private sealed class ContainerVerdicts
    {
        private readonly BoundedMemo<string, bool> _present = new(ContainerCapacity, comparer: StringComparer.Ordinal);

        public async ValueTask Present(
            AdapterGraph graph,
            AdapterNode node,
            IContainerProvisioning store,
            ContainerName container,
            CancellationToken ct)
            => await _present.Get(container.Value, async (_, token) =>
            {
                if (await store.ContainerExists(container, token).ConfigureAwait(false)) return true;
                if (!ProvisioningGate.Allows(graph, store.Consent))
                {
                    throw new AdapterFailureException(
                        new FailureMeaning(AdapterFailureKind.NotFound),
                        nativeCode: null,
                        retrySafe: false,
                        $"Container '{container.Logical}' ({container.Value}) does not exist on '{node.Id}', and " +
                        $"{ProvisioningGate.Refusal} For this store the consent is {store.ConsentSetting}=true.",
                        nodeId: node.Id);
                }

                await store.CreateContainer(container, token).ConfigureAwait(false);
                return true;
            }, ct).ConfigureAwait(false);
    }
}
