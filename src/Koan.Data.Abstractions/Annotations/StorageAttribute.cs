namespace Koan.Data.Abstractions.Annotations;

/// <summary>
/// Declares the logical storage container for an entity across providers.
/// For relational, maps to schema/table; for document, to database/collection; for vector, to index/collection.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public sealed class StorageAttribute : Attribute, IEntityDeclaration
{
    /// <summary>
    /// Logical name of the storage (table/collection/index). If not provided, a naming strategy will derive it from the type name.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// Optional logical namespace (e.g., schema/database). Adapters may map this to the appropriate concept or ignore it.
    /// </summary>
    public string? Namespace { get; init; }

    /// <summary>The physical layout (DATA-0183). Read without inheritance: an Entity root derived from an abstract base
    /// does not take it from the base. A family variant is stored with its root and takes the root's layout.</summary>
    public StorageLayout Layout { get; init; }

    /// <summary>Whether Koan refuses every write of this Entity. Read without inheritance; a family variant takes its
    /// root's value. A source's ReadOnly setting may override it; Access=ReadOnly always wins.</summary>
    public bool ReadOnly { get; init; }

    /// <summary>
    /// When <see langword="true"/> on a <see cref="StorageLayout.Columns"/> entity, operations on this
    /// single-table brownfield entity ignore an inherited ambient <c>EntityContext.Current?.Partition</c>
    /// instead of refusing with <c>koan.data.columns.partition-unsupported</c>, addressing the unpartitioned
    /// base table directly. Callers without this opt-in can also explicitly clear the ambient partition via
    /// <c>EntityContext.Partition("")</c>.
    /// </summary>
    public bool IgnoreAmbientPartition { get; set; }
}
