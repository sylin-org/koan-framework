namespace Koan.Data.Abstractions.Annotations;

/// <summary>
/// Declares a logical index.
/// Recommended usage is property-anchored: place [Index] on each property that participates in the index.
/// For composite indexes, give the same Name (or Group) to each participating property and set Order to control column order.
/// If used at class-level, name the participating properties via Fields; adapters must resolve to storage names (respecting StorageName, naming strategies, etc.).
/// A class-level index that names none builds nothing, so the mapping refuses it.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = true, Inherited = true)]
public sealed class IndexAttribute : Attribute, IEntityDeclaration
{
    /// <summary>
    /// Optional explicit index name. When applied to multiple properties with the same Name/Group, they compose a composite index.
    /// If omitted, adapters should derive a stable name like ix_{storage}_{joined_property_names}.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// Optional grouping key for composite indexes. If set, attributes sharing the same Group (or Name) compose one index.
    /// Adapters should prefer Name when both are set.
    /// </summary>
    public string? Group { get; init; }

    /// <summary>
    /// For composite indexes declared at the property level, controls the position of the property in the index.
    /// Defaults to 0; adapters should order ascending.
    /// </summary>
    public int Order { get; init; }

    /// <summary>
    /// For class-level usage only, and required there: the set of property names participating in the index. Not used when the attribute is applied to a property.
    /// </summary>
    public string[]? Fields { get; init; }

    /// <summary>
    /// Whether the index enforces uniqueness when supported.
    /// </summary>
    public bool Unique { get; init; }

    /// <summary>
    /// Whether the application depends on this index existing natively.
    ///
    /// <para>By default a store that cannot build a declared index says so and carries on: the reads still
    /// return the right rows, more slowly, and the shortfall is reported as unproved. Set this when slower is
    /// not an acceptable answer — a hot path, a large container, a latency budget — and a store that cannot
    /// build it will refuse the container outright, naming the capability and what to do instead, rather than
    /// letting the application discover the shortfall under load (DATA-0119 rule 3).</para>
    ///
    /// <para>Not every store can build every index. SQL Server, for one, cannot key free text at all.</para>
    /// </summary>
    public bool Required { get; init; }

    /// <summary>
    /// Marks this as a TTL (time-to-live) index on a single absolute-expiry timestamp property: the store deletes a row
    /// once that timestamp is in the past. Honored only by adapters that support native TTL indexes
    /// (<see cref="Capabilities.DataCapabilities.NativeExpiry"/>, e.g. Mongo <c>expireAfterSeconds = 0</c>); adapters
    /// without the capability ignore the index entirely (they don't build a redundant plain index). A null timestamp is
    /// never expired.
    /// </summary>
    public bool Ttl { get; init; }

    /// <summary>
    /// Helper for adapters: when attached to a property, adapters can treat it as a single-field index on that property.
    /// When class-level, returns the provided Fields[], and refuses a declaration that names none.
    /// </summary>
    public static IReadOnlyList<string> ResolveFieldsFor(Type entityType, IndexAttribute index, string? anchoredPropertyName)
        => ResolveFieldsFor(entityType, index.Name, index.Group, index.Fields, anchoredPropertyName);

    /// <summary>
    /// Shared field-resolution helper for <see cref="IndexAttribute"/> and <see cref="UniqueAttribute"/>: returns the anchored
    /// property when property-level, or validates and returns <paramref name="fields"/> when class-level.
    /// </summary>
    public static IReadOnlyList<string> ResolveFieldsFor(
        Type entityType,
        string? indexName,
        string? group,
        string[]? fields,
        string? anchoredPropertyName)
    {
        if (!string.IsNullOrWhiteSpace(anchoredPropertyName)) return new[] { anchoredPropertyName };
        if (fields is { Length: > 0 }) return fields;
        throw new InvalidOperationException(
            $"Index '{indexName ?? group ?? "<unnamed>"}' on '{entityType.FullName}' is declared on the class and names no properties, so it would build nothing. " +
            "Put [Index] or [Unique] on each property it covers, or name them with Fields.");
    }
}

/// <summary>
/// Declares a unique index on a property or composite properties of an entity (DATA-0173).
/// Equivalent to <see cref="IndexAttribute"/> with <see cref="IndexAttribute.Unique"/> set to <see langword="true"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = true, Inherited = true)]
public sealed class UniqueAttribute : Attribute, IEntityDeclaration
{
    /// <inheritdoc cref="IndexAttribute.Name"/>
    public string? Name { get; init; }

    /// <inheritdoc cref="IndexAttribute.Group"/>
    public string? Group { get; init; }

    /// <inheritdoc cref="IndexAttribute.Order"/>
    public int Order { get; init; }

    /// <inheritdoc cref="IndexAttribute.Fields"/>
    public string[]? Fields { get; init; }

    /// <inheritdoc cref="IndexAttribute.Required"/>
    public bool Required { get; init; }
}
