namespace Koan.Data.Abstractions.Diagnostics;

/// <summary>How one Entity property binds its container, and what the store can do with it (DATA-0183).</summary>
public sealed record SchemaPropertyBinding
{
    /// <summary>The property name.</summary>
    public required string Property { get; init; }

    /// <summary>The property's CLR type name.</summary>
    public required string ClrType { get; init; }

    /// <summary>How the property binds.</summary>
    public required SchemaBindingState State { get; init; }

    /// <summary>The column the property binds, in catalog spelling.</summary>
    public string? Column { get; init; }

    /// <summary>The resolution rule that bound it: <c>declared</c>, <c>exact</c>, <c>case</c>, <c>fold</c>,
    /// <c>renamed-from</c> or <c>primary-key</c>.</summary>
    public string? Rule { get; init; }

    /// <summary>The bound column's native type spelling, when the catalog gives one.</summary>
    public string? NativeType { get; init; }

    /// <summary>The bound column's family, when Koan could tell.</summary>
    public string? Family { get; init; }

    /// <summary>The codec id that encodes the value, or <c>driver</c> when the value reaches the driver untouched.</summary>
    public string? Encoding { get; init; }

    /// <summary>Whether the store can compare the stored value for equality.</summary>
    public bool Filterable { get; init; }

    /// <summary>Whether the store can compare the stored value by range.</summary>
    public bool Rangeable { get; init; }

    /// <summary>Whether the store can order by the stored value.</summary>
    public bool Orderable { get; init; }

    /// <summary>A caveat code from <see cref="SchemaInvestigationCodes.Caveats"/>, when the binding carries one.</summary>
    public string? Caveat { get; init; }
}
