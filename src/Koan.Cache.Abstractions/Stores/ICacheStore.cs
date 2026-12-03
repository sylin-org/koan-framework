using System;
using System.Threading;
using System.Threading.Tasks;

namespace Koan.Cache.Abstractions.Stores;

/// <summary>
/// A cache store (ARCH-0151, cache layer 2): four members over values the cache layer builds. The layer owns
/// expiry, the stored record, tags and the name (<see cref="CacheKeyName"/>); the store keeps the bytes it is given and honours one instant,
/// <see cref="CacheDeadline"/>, after which no reader may see the record.
/// </summary>
/// <remarks>
/// A store declares <see cref="Placement"/> so the topology can assign it to the Local or Remote tier, and
/// <c>[ProviderPriority(N)]</c> on the class orders stores that share a placement. A capability is an interface the
/// store implements: <see cref="ITagIndex"/>.
/// </remarks>
public interface ICacheStore
{
    /// <summary>Unique store identifier, matched against <c>CacheOptions.LocalProvider</c> / <c>RemoteProvider</c>.</summary>
    string Name { get; }

    /// <summary>Whether this store is process-local or shared across nodes.</summary>
    CacheStorePlacement Placement { get; }

    /// <summary>The record stored under <paramref name="key"/> with the instant it was given, or null.</summary>
    ValueTask<CacheRecord?> Read(CacheKeyName key, CancellationToken ct);

    /// <summary>Stores <paramref name="record"/> under <paramref name="key"/>, replacing what was there, to be removed at
    /// <paramref name="removeAt"/> (never, when null).</summary>
    ValueTask Write(CacheKeyName key, ReadOnlyMemory<byte> record, CacheDeadline? removeAt, CancellationToken ct);

    /// <summary>Moves the instant of the record under <paramref name="key"/>; null keeps it until removed. Nothing
    /// happens when there is no record.</summary>
    ValueTask Expire(CacheKeyName key, CacheDeadline? removeAt, CancellationToken ct);

    /// <summary>Removes the record under <paramref name="key"/>; true when one was there.</summary>
    ValueTask<bool> Remove(CacheKeyName key, CancellationToken ct);
}
