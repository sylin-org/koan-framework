namespace Koan.Data.Abstractions.Diagnostics;

/// <summary>One column of the container as its catalog describes it (DATA-0183). Catalog metadata only; never a row
/// value.</summary>
public sealed record SchemaPhysicalColumn
{
    /// <summary>The column name in catalog spelling.</summary>
    public required string Name { get; init; }

    /// <summary>The store's own type spelling, when the catalog gives one.</summary>
    public string? NativeType { get; init; }

    /// <summary>The column family Koan read from the native type, when it could tell.</summary>
    public string? Family { get; init; }

    /// <summary>Whether the column accepts NULL, when the catalog says.</summary>
    public bool? Nullable { get; init; }

    /// <summary>Whether the column has a default, when the catalog says.</summary>
    public bool? HasDefault { get; init; }

    /// <summary>Whether the store supplies the value on insert (an identity, a sequence, a rowid).</summary>
    public bool IsGenerated { get; init; }

    /// <summary>Whether the store computes the value on every write.</summary>
    public bool IsComputed { get; init; }

    /// <summary>Whether the column is part of the primary key.</summary>
    public bool IsKey { get; init; }

    /// <summary>The property bound to this column; null when no property binds it.</summary>
    public string? BoundTo { get; init; }

    /// <summary>A C# property declaration that would bind this column, for an unmapped column.</summary>
    public string? SuggestedProperty { get; init; }
}
