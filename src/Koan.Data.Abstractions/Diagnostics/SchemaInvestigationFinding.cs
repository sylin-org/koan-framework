namespace Koan.Data.Abstractions.Diagnostics;

/// <summary>One finding of a schema investigation (DATA-0183). Never carries a row value, a connection string or a
/// server name.</summary>
public sealed record SchemaInvestigationFinding
{
    /// <summary>The stable code, one of <see cref="SchemaInvestigationCodes"/>.</summary>
    public required string Code { get; init; }

    /// <summary>How much the finding matters.</summary>
    public required SchemaFindingSeverity Severity { get; init; }

    /// <summary>What the finding is about: a property, a column, <c>"Table"</c> or <c>"Entity"</c>.</summary>
    public required string Subject { get; init; }

    /// <summary>The corrective text that names the Entity, the source and the subject.</summary>
    public required string Detail { get; init; }

    /// <summary>The one concrete correction, when the finding has one.</summary>
    public string? Correction { get; init; }
}
