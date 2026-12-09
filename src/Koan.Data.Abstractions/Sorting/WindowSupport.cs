namespace Koan.Data.Abstractions.Sorting;

/// <summary>
/// What a store declares about the read window (READ-WINDOW §3): for a given order, whether it judges the comparison
/// (applies the order, compares a seek over the order's members) and takes the page from it, by offset or after a
/// seek. The answer is whole: a store that judges an order applies every term of it, the seek and the take; a store
/// that does not judges none of it, and Koan judges the comparison and the take over the candidates the store's filter
/// returns. There is no partial sort.
///
/// <para>The answer belongs to the order, not to the store, because one store judges some orders and not others: a
/// column whose stored form does not keep its order, a collection term a dialect cannot spell, a member a row converter
/// claims. It is declared per host shape: a store answers from what it has compiled for its binding, and the same
/// order gets the same answer for the life of that binding. One exception stands until card RW4 (register R93): a
/// relational table whose stored forms come from the catalog answers from its mapping until its first bind, and from
/// the bound traits after it; execution re-checks the bound traits, so an order the bound column cannot keep is
/// refused by the receipt before any row is read, never applied wrongly.</para>
/// </summary>
public sealed class WindowSupport
{
    private readonly Func<IReadOnlyList<SortSpec>, bool> _judges;

    /// <param name="judges">Whether the store judges the comparison and the take for an order. The order is total
    /// (it ends with the identity) whenever it carries a seek or a take.</param>
    /// <param name="nulls">Where the store places a null when it judges an order (owner decision O4).</param>
    public WindowSupport(Func<IReadOnlyList<SortSpec>, bool> judges, NullPlacement nulls = NullPlacement.Undeclared)
    {
        _judges = judges ?? throw new ArgumentNullException(nameof(judges));
        Nulls = nulls;
    }

    /// <summary>A store that judges no window: Koan applies every order, seek and take.</summary>
    public static WindowSupport None { get; } = new(static _ => false);

    /// <summary>Whether the store judges the comparison and the take for <paramref name="order"/>, whole.</summary>
    public bool Judges(IReadOnlyList<SortSpec> order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return _judges(order);
    }

    /// <summary>
    /// Where the store places a null when it judges an order (owner decision O4, card RW7). A seek that crosses a member
    /// which can hold null continues within or past the null block by this placement (<see cref="WindowSeek.Nulls"/>), so
    /// a keyset, a stream and a seek-continued page keep their null rows. A store that declares
    /// <see cref="NullPlacement.Undeclared"/> does not judge such a read: Koan judges it over the candidates.
    /// </summary>
    public NullPlacement Nulls { get; }
}

/// <summary>Where a store places null relative to every value of a member, in an ascending order; a descending order mirrors it.</summary>
public enum NullPlacement
{
    /// <summary>The store declares nothing: Koan judges any order whose seek can meet a null.</summary>
    Undeclared = 0,
    /// <summary>A null sorts before every value ascending and after every value descending.</summary>
    Low,
    /// <summary>A null sorts after every value ascending and before every value descending.</summary>
    High,
}
