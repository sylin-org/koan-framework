using System;
using System.Threading;
using System.Threading.Tasks;
using Koan.Core.Failures;
using Koan.Core.Nodes;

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
/// <para>A store throws its native failure and never catches to translate it: the layer classifies it through
/// <see cref="Failures"/>, and no cache call fails because a store did (cache layer 12). A store with something to reach
/// declares its node (<see cref="Declare"/>); the layer adds it under the pillar's <c>cache</c> node when it elects the
/// store.</para>
/// </remarks>
public interface ICacheStore
{
    /// <summary>Unique store identifier, matched against <c>CacheOptions.LocalProvider</c> / <c>RemoteProvider</c>.</summary>
    string Name { get; }

    /// <summary>Whether this store is process-local or shared across nodes.</summary>
    CacheStorePlacement Placement { get; }

    /// <summary>What the store's native failures mean (core layer 5.8). A failure it does not map is not a store
    /// failure, and reaches the caller.</summary>
    FailureMap Failures => NoFailures;

    /// <summary>The store's node, under the id the layer gives it: its steps, dependencies and profile; null for a store
    /// with nothing to reach.</summary>
    NodeDeclaration? Declare(string id) => null;

    private static readonly FailureMap NoFailures = new();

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
