using Koan.Core.Nodes;

namespace Koan.Storage.Catalogue;

/// <summary>
/// Rebuilds the catalogue's containers in the background (ARCH-0151, storage section 13), one at a time in the order
/// their first listing asked for them, on core's worker. A stop ends the rebuild in hand; its container is rebuilt on
/// its next listing.
/// </summary>
internal sealed class CatalogueSync(StorageCatalogue catalogue, TimeProvider time) : AdapterWorker(time, TimeSpan.FromSeconds(5))
{
    protected override async Task Work(CancellationToken stopping)
    {
        await foreach (var rebuild in catalogue.Rebuilds.ReadAllAsync(stopping).ConfigureAwait(false))
            await catalogue.Run(rebuild, stopping).ConfigureAwait(false);
    }
}
