using Koan.Data.Abstractions.Annotations;
using Koan.Data.AI.Attributes;
using Koan.Data.Core.Model;
using Koan.Data.Core.Relationships;

namespace Koan.Tests.Data.Core.Specs.ReadWindow;

/// <summary>A row read by stream and keyset page, with a nested member a flat-filter store cannot compare.</summary>
[DataAdapter(ReadWindowStoreFactory.ProviderId)]
public sealed class WindowRecord : Entity
{
    public int Sequence { get; set; }
    public string Title { get; set; } = "";
    public WindowDetail Detail { get; set; } = new();
}

public sealed class WindowDetail
{
    public string Value { get; set; } = "";
}

/// <summary>A row sorted by members that can hold null, and by a collection (card RW7): a stream and a keyset page cross the
/// null block of <see cref="Rank"/> and <see cref="Label"/> by the judge's null placement.</summary>
[DataAdapter(ReadWindowStoreFactory.ProviderId)]
public sealed class RankedRecord : Entity
{
    public int? Rank { get; set; }
    public string? Label { get; set; }
    public List<int> Scores { get; set; } = [];
}

/// <summary>An expiring row keyed by an integer, so a store that compares only numbers seeks on its identity and its
/// sequence while it cannot compare its expiry.</summary>
[DataAdapter(ReadWindowStoreFactory.ProviderId)]
public sealed class ExpiringCounter : Entity<int>
{
    public int Sequence { get; set; }

    [Ttl]
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>An expiring row read through a counterpart.</summary>
[DataAdapter(ReadWindowStoreFactory.ProviderId)]
public sealed class ExpiringNote : Entity
{
    public string Title { get; set; } = "";

    [Ttl]
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>A tree whose rows cascade to their children.</summary>
[DataAdapter(ReadWindowStoreFactory.ProviderId)]
public sealed class WindowNode : Entity
{
    [Parent<WindowNode>(OnDelete = DeleteBehavior.Cascade)]
    public string? ParentId { get; set; }
}

/// <summary>A row whose load lifecycle the stage-order host counts.</summary>
[DataAdapter(ReadWindowStoreFactory.ProviderId)]
public sealed class LoadedRecord : Entity
{
    public int Sequence { get; set; }
}

/// <summary>A row whose <see cref="Body"/> the stage-order host stores transformed (upper case) and reverses on read.</summary>
[DataAdapter(ReadWindowStoreFactory.ProviderId)]
public sealed class TransformedRecord : Entity
{
    public int Sequence { get; set; }
    public string Body { get; set; } = "";
}

/// <summary>A row with a native full-text index.</summary>
[DataAdapter(ReadWindowStoreFactory.ProviderId)]
public sealed class SearchRecord : Entity
{
    [Searchable] public string Title { get; set; } = "";
    public string Kind { get; set; } = "";
}

/// <summary>A row searched by the hybrid (vector and keyword) provider.</summary>
[DataAdapter(ReadWindowStoreFactory.ProviderId)]
[Embedding(Template = "{Title}", Dimensions = 5)]
public sealed class HybridRecord : Entity
{
    public string Title { get; set; } = "";
    public string Kind { get; set; } = "";
}

/// <summary>The root of a family read through its root: a variant reads the root's rows that are the variant (R86).</summary>
[DataAdapter(ReadWindowStoreFactory.ProviderId)]
public class WindowMedia : Entity
{
    public int Sequence { get; set; }
}

/// <summary>A variant with a member the root does not have.</summary>
public sealed class WindowAnime : WindowMedia
{
    public int Episodes { get; set; }
}

/// <summary>Another variant of the same root.</summary>
public sealed class WindowManga : WindowMedia
{
    public int Volumes { get; set; }
}
