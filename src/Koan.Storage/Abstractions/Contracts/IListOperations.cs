namespace Koan.Storage.Abstractions;

public interface IListOperations
{
    /// <summary>
    /// Lists objects in a container with optional prefix filtering
    /// </summary>
    /// <param name="container">Container to list objects from</param>
    /// <param name="prefix">Optional prefix to filter objects (e.g., "backups/"); compared ordinally, case-sensitive</param>
    /// <param name="ct">Cancellation token</param>
    /// <returns>Enumerable of object information</returns>
    IAsyncEnumerable<ListedBlob> ListObjects(ContainerName container, string? prefix = null, CancellationToken ct = default);
}

/// <summary>
/// A store whose listing states the content type written natively, at no request beyond the listing itself (Local,
/// from its own records). The layer fills an application's listing from it instead of asking <see cref="IBlobStore.Head"/>
/// per object.
/// </summary>
public interface ITypedListing
{
    /// <summary>Lists as <see cref="IListOperations.ListObjects"/> does, each item with the content type written.</summary>
    IAsyncEnumerable<StorageObjectInfo> ListTyped(ContainerName container, string? prefix = null, CancellationToken ct = default);
}

/// <summary>
/// One object as a store lists it: key, length, last change and entity tag, nothing more on any store (ARCH-0151,
/// storage layer 3, "Content type and ETag"). The content type is <see cref="IBlobStore.Head"/>'s answer; the layer
/// composes it into the application's <see cref="StorageObjectInfo"/>.
/// </summary>
public record ListedBlob(
    string Key,
    long Size,
    DateTimeOffset LastModified,
    string? ETag = null
);

/// <summary>
/// One object as the storage module lists it for an application: what the store listed and the content type written,
/// filled on every store unless the listing was asked for as <see cref="StorageListing.Fast"/>; and the SHA-256 of its
/// bytes (lower-case hex) where the Entity catalogue of instances knows it, else null.
/// </summary>
public record StorageObjectInfo(
    string Key,
    long Size,
    DateTimeOffset LastModified,
    string? ContentType = null,
    string? ETag = null,
    string? ContentHash = null
);

/// <summary>What an application's listing states beyond what the store lists.</summary>
public enum StorageListing
{
    /// <summary>Every item carries its content type: natively where the store states it
    /// (<see cref="ITypedListing"/>), otherwise from <see cref="IBlobStore.Head"/> per item, asked as the listing is
    /// enumerated with a bounded number in flight, so a caller that stops early pays only for what it read.</summary>
    Complete,

    /// <summary>The store's listing as it is: no request per item, and <see cref="StorageObjectInfo.ContentType"/> is
    /// null.</summary>
    Fast
}