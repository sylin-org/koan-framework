namespace Koan.Data.Abstractions.Diagnostics;

/// <summary>How one Entity property binds its container (DATA-0183).</summary>
public enum SchemaBindingState
{
    /// <summary>The property binds one column it reads and writes.</summary>
    Bound = 0,

    /// <summary>The property binds a column through a prior name declared with <c>[RenamedFrom]</c>.</summary>
    BoundByAlias = 1,

    /// <summary>The property binds a column Koan reads but never writes (store-computed or store-generated).</summary>
    ReadOnly = 2,

    /// <summary>No column resolves for the property.</summary>
    Unbound = 3,

    /// <summary>More than one column matches the property.</summary>
    Ambiguous = 4,

    /// <summary>The property is not persisted.</summary>
    NotPersisted = 5,

    /// <summary>The property lives inside Koan's document column.</summary>
    InDocument = 6,

    /// <summary>The property is produced by the Entity's row converter; Koan binds no column for it.</summary>
    Converted = 7
}
