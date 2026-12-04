using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.Storage.Catalogue;

/// <summary>
/// One object a store holds, as the Entity catalogue of instances records it (ARCH-0151, storage section 13): a
/// rebuildable view of the store, never its truth. Keyed by the store's node, the physical container and the physical
/// key, at host level: every scope's objects are rows here, and an application reaches them only through the scoped
/// listing of <see cref="Abstractions.IStorageService"/>.
/// </summary>
[FrameworkEntity]
internal sealed class StoredInstance : Entity, IAmbientExempt
{
    /// <summary>The store's node id, <c>storage:&lt;name&gt;</c>.</summary>
    [Index(Group = "ix_stored_instance", Order = 0)]
    public string Store { get; set; } = "";

    /// <summary>The physical container.</summary>
    [Index(Group = "ix_stored_instance", Order = 1)]
    public string Container { get; set; } = "";

    /// <summary>The physical key.</summary>
    [Index(Group = "ix_stored_instance", Order = 2)]
    public string Key { get; set; } = "";

    public long Size { get; set; }

    public string? ContentType { get; set; }

    /// <summary>SHA-256 of the bytes in lower-case hex: from the layer's write, or from a store that states it
    /// (<see cref="Abstractions.IContentHashes"/>); null when neither did.</summary>
    public string? ContentHash { get; set; }

    public string? ETag { get; set; }

    public DateTimeOffset LastModified { get; set; }

    /// <summary>The rebuild pass that last reconciled this row; null denotes a pre-stamp row.</summary>
    public string? RebuildStamp { get; set; }

    /// <summary>The row id of <paramref name="key"/> in <paramref name="container"/> on <paramref name="store"/>.</summary>
    public static string IdOf(string store, string container, string key) => $"{store}|{container}|{key}";
}

/// <summary>What the catalogue knows of one container of one store.</summary>
internal enum StoredContainerState
{
    /// <summary>Every object the store holds in the container is a row: listings are answered from the catalogue.</summary>
    Current,

    /// <summary>Being rebuilt by listing the store; the store answers listings until it is current.</summary>
    Rebuilding,

    /// <summary>The store cannot be listed: rows come from the writes and deletes through the layer only.</summary>
    ForwardOnly
}

/// <summary>The catalogue's state for one container of one store.</summary>
[FrameworkEntity]
internal sealed class StoredContainer : Entity, IAmbientExempt
{
    /// <summary>The store's node id.</summary>
    public string Store { get; set; } = "";

    /// <summary>The physical container.</summary>
    public string Container { get; set; } = "";

    public StoredContainerState State { get; set; }

    /// <summary>When it last became current.</summary>
    public DateTimeOffset? Completed { get; set; }

    /// <summary>The row id of <paramref name="container"/> on <paramref name="store"/>.</summary>
    public static string IdOf(string store, string container) => $"{store}|{container}";
}
