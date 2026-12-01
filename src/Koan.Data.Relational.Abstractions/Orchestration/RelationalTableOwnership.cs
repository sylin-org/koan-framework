namespace Koan.Data.Relational.Orchestration;

/// <summary>
/// Who shapes the table a route binds, and therefore which schema law the orchestrator applies to it (DATA-0183).
/// </summary>
public enum RelationalTableOwnership
{
    /// <summary>Not stated: an explicit DATA-0110 map, governed exactly as before DATA-0183.</summary>
    Unspecified = 0,

    /// <summary>Koan's convention table (identity plus one document column), which Koan creates and evolves.</summary>
    Framework = 1,

    /// <summary>A table Koan did not create (the Columns layout). Koan never creates, alters, indexes, rebuilds or
    /// truncates it.</summary>
    Foreign = 2
}
