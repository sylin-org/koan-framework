using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Koan.Cache.Abstractions.Stores;

/// <summary>
/// A store's own index from a tag to the keys written with it (cache layer 4). On a store without one the layer keeps
/// an index in the process: exact for a local store, and only this node's keys for a remote one. Tags arrive as
/// names the layer issued (normalised, qualified, with the host particle); compare them ordinally. The layer checks each key against its record, so an index may
/// keep a key a little longer than its record.
/// </summary>
public interface ITagIndex
{
    /// <summary>Lists <paramref name="key"/> under each of <paramref name="tags"/>, for at least as long as
    /// <paramref name="removeAt"/> keeps the record.</summary>
    ValueTask Index(CacheKeyName key, IReadOnlyCollection<CacheKeyName> tags, CacheDeadline? removeAt, CancellationToken ct);

    /// <summary>The keys listed under <paramref name="tag"/>.</summary>
    IAsyncEnumerable<CacheKeyName> Keys(CacheKeyName tag, CancellationToken ct);

    /// <summary>Removes <paramref name="key"/> from each of <paramref name="tags"/>.</summary>
    ValueTask Unindex(CacheKeyName key, IReadOnlyCollection<CacheKeyName> tags, CancellationToken ct);
}
