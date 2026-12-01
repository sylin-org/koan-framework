namespace Koan.Data.Abstractions.Diagnostics;

/// <summary>What kind of storage an Entity's container is, as its catalog shows it (DATA-0183).</summary>
public enum SchemaParadigm
{
    /// <summary>The adapter could not say, or did not read the catalog.</summary>
    Unknown = 0,

    /// <summary>The container does not exist.</summary>
    Absent = 1,

    /// <summary>A relational table in Koan's shape: identity plus one document column.</summary>
    RelationalDocument = 2,

    /// <summary>A relational table without Koan's document column: one native column per value.</summary>
    RelationalFlatColumns = 3,

    /// <summary>A document store's collection.</summary>
    DocumentStore = 4,

    /// <summary>A key-value store's keyspace.</summary>
    KeyValue = 5
}
