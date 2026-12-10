using System.Reflection;
using Koan.Data.Abstractions.Annotations;

namespace Koan.Data.Abstractions.Pipeline;

/// <summary>
/// A declarative descriptor for a CLASSIFIED POCO PROPERTY — an existing backing property whose VALUE the
/// framework round-trips (transform on write, reverse on read). The structural inverse of
/// <see cref="ManagedFieldDescriptor"/> (which <i>injects</i> a non-POCO, one-way, ambient-sourced field): a
/// classified field has a backing <see cref="Property"/>, is round-trip, entity-sourced, and value-PROTECTED.
/// ARCH-0098 §1.
///
/// <para>This is data, not behaviour: it carries the declared <see cref="Category"/> and two Expression-compiled
/// accessors. Handling remains owned by an optional field-transform contributor, never the Entity fact.</para>
/// </summary>
/// <param name="Property">The backing POCO property whose value is protected.</param>
/// <param name="ColumnName">The member's storage column name (<c>[Column]</c> ?? <c>[StorageName]</c> ?? the CLR name),
/// which binds the ciphertext's associated data, so it must never change for a stored field.</param>
/// <param name="Category">The declared classification category fact.</param>
/// <param name="Getter">Reads the property value (boxed); compiled once per type.</param>
/// <param name="Setter">Writes the property value (boxed); compiled once per type.</param>
public sealed record ClassifiedFieldDescriptor(
    PropertyInfo Property,
    string ColumnName,
    ClassificationCategory Category,
    Func<object, object?> Getter,
    Action<object, object?> Setter)
{
    /// <summary>
    /// Null for a member of the Entity itself, whose owner is the Entity. For a member nested in an owned object or a
    /// collection element (SEC-0045), the objects that own <see cref="Property"/> in one Entity, each read with
    /// <see cref="Getter"/> and written with <see cref="Setter"/>. With <c>forWrite</c> true every object and
    /// collection on the path is copied onto its parent first, so a write transform never changes the caller's
    /// instance; with it false the owners are the materialized objects themselves.
    /// </summary>
    public Func<object, bool, IEnumerable<object>>? Owners { get; init; }
}
