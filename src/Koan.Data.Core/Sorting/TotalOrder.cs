using Koan.Data.Abstractions.Sorting;

namespace Koan.Data.Core.Sorting;

/// <summary>
/// The one stage that makes an order total (register R76): the members a caller named, up to and including the Entity
/// identity, and the identity after them when they do not name it. A window over a total order holds the same rows in
/// the same places on every read, so a page, a stream batch and a keyset continuation can continue from a key.
///
/// <para><b>The tie-break follows the last member named</b>, and ascends where none is named (ruling of card RW3):
/// <c>-LastActivityAt</c> becomes <c>-LastActivityAt, -Id</c>. One index on the members and the identity then serves
/// the order forwards or backwards, the seek over it is a single range in one direction, and the reverse of an order is
/// exactly its reverse. <see cref="Querying.Keyset{TEntity}"/> already broke ties this way, and its keys are the only
/// continuation an application holds, so none of them changes meaning.</para>
///
/// <para>The identity is matched by its name, as the filter planner and the keyset match it: a caller's
/// <c>OrderBy(record =&gt; record.Id)</c> reflects through the Entity's own type, so its member is not the descriptor's
/// object, yet it is the identity. Members after the identity are dropped: a unique key leaves no tie for them to break,
/// and a store may refuse an order that names a column twice.</para>
/// </summary>
internal static class TotalOrder
{
    /// <summary><paramref name="order"/> made total for <paramref name="entityType"/>: its members up to the identity, then
    /// the identity in the direction of the last member, or ascending where <paramref name="order"/> is empty.</summary>
    public static IReadOnlyList<SortSpec> Of(Type entityType, IReadOnlyList<SortSpec> order)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(order);
        var identity = Model.EntityDescriptor.For(entityType).Identity.Property;
        for (var index = 0; index < order.Count; index++)
            if (IsIdentity(entityType, order[index].Path))
                return index == order.Count - 1 ? order : order.Take(index + 1).ToArray();
        var tiebreak = new SortSpec(
            new MemberPath(entityType, [identity], identity.PropertyType, traversesCollection: false, collectionSegmentIndex: -1),
            Desc: order.Count > 0 && order[^1].Desc);
        return order.Count == 0 ? [tiebreak] : [.. order, tiebreak];
    }

    /// <summary>
    /// Whether an identity of <paramref name="type"/> has an order every store applies alike, to ORDER BY and to a
    /// comparison, so a seek on it continues where the order left off: proven for string, Guid, int and long on SQLite,
    /// PostgreSQL and MongoDB (DATA-0107). A read over any other identity is not continued from a key; no other key shape
    /// is inferred merely because business fields of that CLR type have portable ordering.
    /// </summary>
    public static bool IsProviderStableIdentifierType(Type type)
        => type == typeof(string) || type == typeof(Guid) || type == typeof(int) || type == typeof(long);

    /// <summary>Whether <paramref name="path"/> is <paramref name="entityType"/>'s identity, matched by name.</summary>
    public static bool IsIdentity(Type entityType, MemberPath path)
        => path.Members.Count == 1 && !path.TraversesCollection &&
           string.Equals(path.Members[0].Name, Model.EntityDescriptor.For(entityType).Identity.Property.Name, StringComparison.Ordinal);
}
