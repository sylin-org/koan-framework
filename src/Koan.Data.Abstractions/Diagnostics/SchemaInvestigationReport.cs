namespace Koan.Data.Abstractions.Diagnostics;

/// <summary>
/// How one Entity binds its store's schema on one source, read from catalog metadata only (DATA-0183, ruling Q4):
/// no row, no sample, no count, no DDL, no readiness and no provisioning. Never carries a row value, a connection
/// string or a server name.
/// </summary>
public sealed record SchemaInvestigationReport
{
    /// <summary>The Entity's full type name.</summary>
    public required string Entity { get; init; }

    /// <summary>The source the Entity's route resolves to.</summary>
    public required string Source { get; init; }

    /// <summary>The adapter that answered.</summary>
    public required string Provider { get; init; }

    /// <summary>What kind of storage the container is.</summary>
    public required SchemaParadigm Paradigm { get; init; }

    /// <summary>The layout word (<see cref="SchemaInvestigationCodes.LayoutDocument"/>,
    /// <see cref="SchemaInvestigationCodes.LayoutColumns"/> or <see cref="SchemaInvestigationCodes.LayoutDeclaredMap"/>);
    /// null when the adapter did not read the catalog.</summary>
    public string? Layout { get; init; }

    /// <summary>The storage policy's layout reason, one of the <c>Layout*</c> reasons of <see cref="StoragePolicyCodes"/>.</summary>
    public string? LayoutReason { get; init; }

    /// <summary>Whether the storage policy refuses writes of the Entity on this route.</summary>
    public bool ReadOnly { get; init; }

    /// <summary>The storage policy's read-only reason, one of the read-only or writable reasons of <see cref="StoragePolicyCodes"/>.</summary>
    public string? ReadOnlyReason { get; init; }

    /// <summary>The container in catalog spelling, <c>schema.table</c> when qualified.</summary>
    public string? Container { get; init; }

    /// <summary>Whether the container exists; null when the catalog was not read.</summary>
    public bool? ContainerExists { get; init; }

    /// <summary>The primary key columns in key order.</summary>
    public IReadOnlyList<string> PrimaryKey { get; init; } = [];

    /// <summary>One binding per Entity property.</summary>
    public IReadOnlyList<SchemaPropertyBinding> Properties { get; init; } = [];

    /// <summary>The container's columns in catalog order.</summary>
    public IReadOnlyList<SchemaPhysicalColumn> Columns { get; init; } = [];

    /// <summary>What the investigation found.</summary>
    public IReadOnlyList<SchemaInvestigationFinding> Findings { get; init; } = [];

    /// <summary>Whether reads of the Entity can be served on this route as bound.</summary>
    public bool ReadsServiceable { get; init; }

    /// <summary>Whether writes of the Entity can be served on this route as bound.</summary>
    public bool WritesServiceable { get; init; }

    /// <summary>A C# Entity declaration that would bind the container, for a flat table or a dry run.</summary>
    public string? SuggestedEntitySource { get; init; }
}
