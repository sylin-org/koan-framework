namespace Koan.Data.Abstractions.Annotations;

/// <summary>How a store holds an Entity (DATA-0183). Only relational adapters honour Columns.</summary>
public enum StorageLayout
{
    /// <summary>Koan's shape: identity plus one structured document (today's behaviour).</summary>
    Document = 0,

    /// <summary>A table Koan does not shape: each persisted property binds one native column.</summary>
    Columns = 1
}
