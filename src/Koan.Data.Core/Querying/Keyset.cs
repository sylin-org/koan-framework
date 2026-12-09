using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Core.Sorting;

namespace Koan.Data.Core.Querying;

/// <summary>
/// A declared order a list continues through (DATA-0170): the members it names, then the Entity identity, which breaks every tie. A page
/// is read after a <see cref="KeysetKey"/>, the place of the last row the page before it held, never at a numbered position, so a row
/// present for the whole reading is read once whatever another writer inserts or removes ahead of it, each page costs the same however
/// deep it is, and nothing is counted.
/// <code>
/// static readonly Keyset&lt;Post&gt; Latest = Keyset&lt;Post&gt;.By(order => order.OrderByDescending(post => post.LastActivityAt));
/// var page = await Post.Page(Latest, after, 20, post => post.TangentId == tangent, ct); // page.Items, page.Next
/// </code>
/// <para>The seek, the order and the take are one window with one judge (READ-WINDOW §3, rule 1). Where the store declares it judges this
/// order, the seek and the order use the store's own comparison of each member (text by its collation, a date by its stored form), and Koan
/// finishes any filter the store cannot apply, continuing by seek until the page fills. Where it does not, Koan judges the comparison over
/// the candidates the store's filter returns. Either way the page is served (DATA-0170, amended 2026-12-09); an order marked
/// <see cref="Required"/> refuses a page the store does not judge in bounded calls instead. A member that can hold null keeps its null rows:
/// they form one block, placed where the judge of the comparison places null (the store's declared placement, or Koan's, nulls low, where
/// Koan judges), and a key on a row that holds null continues within that block or past it (owner decision O4). A store that declares no
/// placement does not judge an order a seek crosses a nullable member in. The identity follows the direction of the last member named, or
/// ascends where none is named.</para>
/// <para>The application decides its own loop: a reader that judges rows itself reads <see cref="KeysetPage{TEntity}.Next"/> again until its
/// page is full.</para>
/// </summary>
public sealed class Keyset<TEntity> where TEntity : class
{
    private static readonly JsonSerializerOptions KeyJson = new(JsonSerializerDefaults.General);

    private readonly FieldPath[] _fields;
    private readonly MemberInfo[][] _members;
    private readonly bool[] _nullable;

    private Keyset(Keyset<TEntity> source, bool required)
    {
        Order = source.Order;
        _fields = source._fields;
        _members = source._members;
        _nullable = source._nullable;
        IsRequired = required;
    }

    private Keyset(IReadOnlyList<SortSpec> named)
    {
        var where = typeof(TEntity).Name;
        var identity = Model.EntityDescriptor.For(typeof(TEntity)).Identity.Property;
        if (!Sorting.TotalOrder.IsProviderStableIdentifierType(identity.PropertyType))
            throw new InvalidOperationException($"A keyset order over {where} breaks its ties by the identity, and an identity of type {identity.PropertyType.Name} has no order every store applies alike. Use a string, Guid, int or long identity.");

        var order = new List<SortSpec>();
        foreach (var spec in named)
        {
            foreach (var member in spec.Path.Members)
                MemberPathResolver.EnsureSortable(typeof(TEntity), member);
            if (IsIdentity(spec.Path, identity))
            {
                order.Add(spec);
                break;
            }
            if (spec.Path.TraversesCollection || spec.Aggregation != SortAggregation.None)
                throw new InvalidOperationException($"A keyset order over {where} names '{spec.Path.DotPath}', which holds many values; name one value.");
            if (!IsScalar(spec.Path.ValueType))
                throw new InvalidOperationException($"A keyset order over {where} names '{spec.Path.DotPath}', a {spec.Path.ValueType.Name}, which no store compares as one value; name a value inside it.");
            order.Add(spec);
        }
        // The one total-order stage breaks the ties: the identity, in the direction of the last member named (R76).
        Order = TotalOrder.Of(typeof(TEntity), order);
        _fields = Order.Select(spec => FieldPath.Of(spec.Path.Members.Select(member => member.Name).ToArray())).ToArray();
        _members = Order.Select(spec => spec.Path.Members.ToArray()).ToArray();
        // A member that can hold null has a null segment in the key; the identity, last, is always set.
        _nullable = Order.Select((spec, index) => index < Order.Count - 1 && WindowSeek.CanHoldNull(spec.Path)).ToArray();
    }

    /// <summary>The order a list continues through: <paramref name="order"/>'s members, then the identity.</summary>
    public static Keyset<TEntity> By(Action<ISortBuilder<TEntity>> order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return new(SortBuilder<TEntity>.Build(order));
    }

    /// <summary>The order a list continues through, in the sort grammar (<c>"-LastActivityAt"</c>, <c>"Order"</c>), then the identity; the
    /// identity alone where <paramref name="order"/> names nothing.</summary>
    public static Keyset<TEntity> By(string? order) => new(SortSpecParser.ParseStrict<TEntity>(order));

    /// <summary>The order as the store applies it: the members named, then the identity.</summary>
    public IReadOnlyList<SortSpec> Order { get; }

    /// <summary>Whether a page in this order must be judged by the store in bounded calls (see <see cref="Required"/>).</summary>
    public bool IsRequired { get; }

    /// <summary>
    /// This order with bounded paging <c>Required</c>: a page the store does not judge in bounded calls (a provider that cannot compare
    /// these members, or one that would read the candidates whole) is refused with <see cref="NotSupportedException"/> before any row
    /// is handed out, rather than taken by Koan over the candidates.
    /// </summary>
    public Keyset<TEntity> Required() => IsRequired ? this : new(this, required: true);

    /// <summary>The place of <paramref name="row"/> in this order, which the page after it continues from.</summary>
    public KeysetKey KeyOf(TEntity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var values = new object?[_members.Length];
        for (var index = 0; index < values.Length; index++)
        {
            object? value = row;
            foreach (var member in _members[index])
                value = value is null ? null : member switch
                {
                    PropertyInfo property => property.GetValue(value),
                    FieldInfo field => field.GetValue(value),
                    _ => null,
                };
            // A null is the key's null-segment flag where the member can hold one; the identity always holds a value.
            values[index] = value ?? (_nullable[index] ? null : throw new InvalidOperationException(
                $"A {typeof(TEntity).Name} in a keyset order holds no '{Order[index].Path.DotPath}', so no page can continue after it."));
        }
        return new KeysetKey(values);
    }

    /// <summary>The key as text, typed by this order's members, so <see cref="Read"/> answers it exactly.</summary>
    public string Write(KeysetKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Values.Count != Order.Count) throw new ArgumentException("The key is not a key of this order.", nameof(key));
        var array = new JsonArray();
        for (var index = 0; index < Order.Count; index++)
            array.Add(JsonSerializer.SerializeToNode(key.Values[index], Order[index].Path.ValueType, KeyJson));
        return array.ToJsonString(KeyJson);
    }

    /// <summary>The key <paramref name="text"/> holds, or null where it is not a key of this order.</summary>
    public KeysetKey? Read(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            if (JsonNode.Parse(text) is not JsonArray array || array.Count != Order.Count) return null;
            var values = new object?[Order.Count];
            for (var index = 0; index < values.Length; index++)
                if ((values[index] = array[index]?.Deserialize(Order[index].Path.ValueType, KeyJson)) is null && !_nullable[index]) return null;
            return new KeysetKey(values);
        }
        catch (Exception error) when (error is JsonException or FormatException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The read of the page after <paramref name="after"/>, or the first page: <paramref name="query"/>'s own filter, then the
    /// window: this order, the seek after <paramref name="after"/>, and <paramref name="take"/> rows. The read stamps the seek with its
    /// judge's null placement.</summary>
    internal QueryDefinition Continue(QueryDefinition query, KeysetKey? after, int take)
        => query
            .WithSort(Order.ToArray())
            .After(after is null ? null : Seek(after))
            .WithPagination(1, take)
            .WithCountStrategy(null);

    /// <summary>The window's seek for <paramref name="key"/>.</summary>
    internal WindowSeek Seek(KeysetKey key)
    {
        if (key.Values.Count != Order.Count) throw new ArgumentException("The key is not a key of this order.", nameof(key));
        return new WindowSeek(key.Values);
    }

    /// <summary>Whether a store declaring <paramref name="window"/> judges this order's window whole, its null segments included,
    /// so the whole keyset read is the store's.</summary>
    internal bool Pushes(WindowSupport window)
        => window.Judges(Order) && (window.Nulls != NullPlacement.Undeclared || !_nullable.Any(static nullable => nullable));

    /// <summary>The order of a read that leads with the identity, which needs nothing after it, or null where the read leads with another member.</summary>
    internal static Keyset<TEntity>? IdentityFirst(IReadOnlyList<SortSpec> sort, Func<MemberPath, bool> isIdentity)
        => sort.Count > 0 && isIdentity(sort[0].Path) && Model.EntityDescriptor.For(typeof(TEntity)).Identity.Property is var identity
            ? new([new SortSpec(new MemberPath(typeof(TEntity), [identity], identity.PropertyType, traversesCollection: false, collectionSegmentIndex: -1), sort[0].Desc)])
            : null;

    private static bool IsIdentity(MemberPath path, PropertyInfo identity)
        => path.Members.Count == 1 && string.Equals(path.Members[0].Name, identity.Name, StringComparison.Ordinal);

    private static bool IsScalar(Type type) => type == typeof(string) || (Nullable.GetUnderlyingType(type) ?? type).IsValueType;

}
