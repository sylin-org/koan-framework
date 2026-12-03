using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Storage.Streams;

namespace Koan.Storage.Abstractions;

/// <summary>
/// A blob store: the members every store implements (ARCH-0151, storage layer 2). What a store can do beyond them is
/// an interface it implements (<see cref="IRangedRead"/>, <see cref="IServerSideCopy"/>, <see cref="IListOperations"/>,
/// <see cref="IPresignOperations"/>), read once by the layer through a capability binding. Whether an object exists is
/// the layer's question, answered from <see cref="Head"/>.
/// </summary>
/// <remarks>
/// The layer builds every name a store receives through <see cref="Names"/>, wraps every call, and classifies what the
/// store throws through <see cref="Failures"/>: a store throws its native failure and never catches to translate it.
/// A missing object or container is <see cref="AdapterFailureKind.NotFound"/>, whichever member met it. <see cref="Head"/>
/// and <see cref="Delete"/> may instead report absence by returning null or false; the layer makes the two one, so an
/// application always sees null from <c>Head</c> and false from <c>Delete</c>.
/// </remarks>
public interface IBlobStore
{
    /// <summary>The provider name a profile elects the store by.</summary>
    string Name { get; }

    /// <summary>The store's physical role in a storage topology.</summary>
    StorageProviderPlacement Placement { get; }

    /// <summary>What the store refuses in a key or a container name, beyond the shared grammar.</summary>
    StorageNames Names => StorageNames.Default;

    /// <summary>What the store's native failures mean.</summary>
    FailureMap Failures => StorageFailures.None;

    /// <summary>
    /// The store's node in the host's graph, <c>storage:&lt;name&gt;</c>: its profile, and the store as owner, so a store
    /// with something to reach is probed through its <see cref="Koan.Core.Routes.IAdapterProbe"/>. The layer declares it,
    /// required, once a profile elects the store.
    /// </summary>
    NodeDeclaration Node => new($"storage:{Name}", "storage") { Owner = this };

    /// <summary>
    /// Writes <paramref name="content"/> at <paramref name="key"/>, reading it to its end; a reader sees the old object or
    /// the new one. The content's hash and length are the layer's from that one read; the store states the entity tag and
    /// last change it gave the object, as its <c>Head</c> would.
    /// </summary>
    Task<WrittenObject> Write(ContainerName container, ObjectKey key, HashedContent content, string? contentType, CancellationToken ct = default);

    /// <summary>Opens the object for reading.</summary>
    Task<Stream> OpenRead(ContainerName container, ObjectKey key, CancellationToken ct = default);

    /// <summary>The object's length, content type, last change and entity tag; null (or a not-found failure) when it
    /// does not exist.</summary>
    Task<ObjectStat?> Head(ContainerName container, ObjectKey key, CancellationToken ct = default);

    /// <summary>Removes the object; false (or a not-found failure) when there was nothing to remove.</summary>
    Task<bool> Delete(ContainerName container, ObjectKey key, CancellationToken ct = default);
}
