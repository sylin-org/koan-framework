namespace Koan.Data.Abstractions.Instructions;

/// <summary>
/// Instruction name constants for general, adapter-agnostic operations.
/// </summary>
public static class DataInstructions
{
    public const string EnsureCreated = "data.ensureCreated";
    public const string Clear = "data.clear";
    public const string Patch = "data.patch";

    /// <summary>
    /// Investigates how the Entity binds its store's schema, from catalog metadata only (DATA-0183): no row, no DDL,
    /// no readiness. Answered with a <see cref="Diagnostics.SchemaInvestigationReport"/> by a repository whose
    /// <see cref="Capabilities.DataCapabilities.SchemaInvestigation"/> is true. Its effect is a read.
    /// </summary>
    public const string SchemaInvestigate = "data.schema.investigate";
}
