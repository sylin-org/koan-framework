using Koan.Cache.Abstractions.Primitives;

namespace Koan.Tests.Cache.Abstractions.Specs;

public class CacheKeyForSpec
{
    private sealed class Todo { }
    private sealed class Product { }
    private sealed class Track<T> { }

    private static class Billing { public sealed class Order { } }
    private static class Shipping { public sealed class Order { } }

    private static readonly string TodoToken = typeof(Todo).FullName!;

    [Fact]
    public void For_generic_with_id_and_partition_produces_canonical_key()
    {
        var key = CacheKey.For<Todo>("abc-123", partition: "archive");

        key.Value.Should().Be($"{TodoToken}:archive:abc-123");
    }

    [Fact]
    public void For_generic_with_null_partition_uses_underscore_sentinel()
    {
        var key = CacheKey.For<Todo>("abc-123");

        key.Value.Should().Be($"{TodoToken}:_:abc-123");
    }

    [Fact]
    public void For_generic_with_whitespace_partition_uses_underscore_sentinel()
    {
        var key = CacheKey.For<Todo>("abc-123", partition: "   ");

        key.Value.Should().Be($"{TodoToken}:_:abc-123");
    }

    [Fact]
    public void For_non_generic_takes_arbitrary_Type()
    {
        var key = CacheKey.For(typeof(Product), "xyz", partition: "tenant-7");

        key.Value.Should().Be($"{typeof(Product).FullName}:tenant-7:xyz");
    }

    [Fact]
    public void For_with_int_id_uses_ToString()
    {
        var key = CacheKey.For<Todo>(42);

        key.Value.Should().Be($"{TodoToken}:_:42");
    }

    [Fact]
    public void For_with_guid_id_uses_ToString()
    {
        var guid = new Guid("019a0000-0000-7000-8000-000000000001");
        var key = CacheKey.For<Todo>(guid);

        key.Value.Should().Be($"{TodoToken}:_:{guid}");
    }

    [Fact]
    public void For_null_id_throws()
    {
        var act = () => CacheKey.For<Todo>(null!);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void For_null_entityType_throws()
    {
        var act = () => CacheKey.For(null!, "id");
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void For_takes_the_partitions_one_spelling_so_every_spelling_is_one_key()
    {
        // ARCH-0159: a partition is one name however it is cased or padded. Every spelling reaches one container,
        // so every spelling is one cache key: an evict under "Archive" removes what a read under "archive" cached.
        // The read path's template renders EntityContext.Partition, which holds the same spelling.
        var key = CacheKey.For<Todo>("abc", partition: "archive");

        key.Value.Should().Be($"{TodoToken}:archive:abc");
        CacheKey.For<Todo>("abc", partition: "  archive  ").Should().Be(key);
        CacheKey.For<Todo>("abc", partition: "Archive").Should().Be(key);
    }

    [Fact]
    public void For_with_IFormattable_id_renders_culture_invariantly()
    {
        // Gap B: the id token is rendered culture-invariantly (matching the read path's CacheKeyTemplate), so a
        // negative-int / DateTime key produces the SAME cache key under any process culture — otherwise an
        // out-of-band evict under a non-invariant culture would silently miss the cached entry.
        var prior = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("ar-SA");
            CacheKey.For<Todo>(-42).Value.Should().Be($"{TodoToken}:_:-42");
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = prior;
        }
    }

    [Fact]
    public void Different_partitions_produce_different_keys_for_same_id()
    {
        var keyA = CacheKey.For<Todo>("abc", partition: "a");
        var keyB = CacheKey.For<Todo>("abc", partition: "b");

        keyA.Should().NotBe(keyB);
    }

    [Fact]
    public void EntityTypeName_non_generic_is_the_full_name()
    {
        CacheKey.EntityTypeName(typeof(Todo)).Should().Be(typeof(Todo).FullName);
    }

    [Fact]
    public void EntityTypeName_closed_generic_appends_type_args()
    {
        // Type.Name alone yields "Track`1" for BOTH — these must differ.
        var track = typeof(CacheKeyForSpec).FullName + "+Track";
        CacheKey.EntityTypeName(typeof(Track<Todo>)).Should().Be($"{track}<{TodoToken}>");
        CacheKey.EntityTypeName(typeof(Track<Product>)).Should().Be($"{track}<{typeof(Product).FullName}>");
    }

    [Fact]
    public void EntityTypeName_nested_generic_recurses()
    {
        var track = typeof(CacheKeyForSpec).FullName + "+Track";
        CacheKey.EntityTypeName(typeof(Track<Track<Todo>>)).Should().Be($"{track}<{track}<{TodoToken}>>");
    }

    [Fact]
    public void Same_named_types_in_different_scopes_do_not_share_a_key()
    {
        CacheKey.For<Billing.Order>("1").Should().NotBe(CacheKey.For<Shipping.Order>("1"));
    }

    [Fact]
    public void Separators_in_partition_and_id_cannot_shift_between_segments()
    {
        CacheKey.For<Todo>("c", "a:b").Should().NotBe(CacheKey.For<Todo>("b:c", "a"));
        CacheKey.For<Todo>("x::tenant=T1").Should().NotBe(CacheKey.For<Todo>("x"));
    }

    [Fact]
    public void For_closed_generics_with_different_args_do_not_collide()
    {
        // The X-generic-typeid-ephemeral guard: Type.Name would collapse both to "Track`1:_:1".
        var a = CacheKey.For(typeof(Track<Todo>), "1");
        var b = CacheKey.For(typeof(Track<Product>), "1");

        a.Should().NotBe(b);
    }
}
