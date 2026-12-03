using System.Text;
using AwesomeAssertions;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Stores;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Stores;

/// <summary>
/// D5a: the framework issues a record's key (data 4). An identity that fits the store's largest key is its own text; a
/// longer one becomes a stable hashed form within it, and two identities never share a key. A store never encodes or
/// hashes an identity itself.
/// </summary>
public sealed class RecordKeySpec
{
    private static readonly StoreProfile Bounded = new(maxKeyBytes: 100);

    [Fact]
    public void An_identity_that_fits_is_its_own_text()
    {
        var key = RecordKeys.Issue("order-17", Bounded);

        key.Identity.Should().Be("order-17");
        key.Text.Should().Be("order-17");
        RecordKeys.Issue(new string('x', 500), new StoreProfile()).Text.Should().HaveLength(500, "no limit, no hashing");
    }

    [Fact]
    public void A_typed_identity_is_issued_in_its_invariant_text()
    {
        var id = Guid.Parse("0191f5a4-6b1e-7c3d-9a2b-4c5d6e7f8091");

        RecordKeys.Issue(id, Bounded).Text.Should().Be("0191f5a4-6b1e-7c3d-9a2b-4c5d6e7f8091");
        RecordKeys.Issue(12.5m, Bounded).Text.Should().Be("12.5");
    }

    [Fact]
    public void A_longer_identity_is_hashed_within_the_largest_key_stably_and_apart()
    {
        var shared = new string('a', 150);
        var first = RecordKeys.Issue(shared + "1", Bounded);
        var second = RecordKeys.Issue(shared + "2", Bounded);

        Encoding.UTF8.GetByteCount(first.Text).Should().BeLessThanOrEqualTo(100);
        first.Text.Should().StartWith("aaaa", "the head stays readable");
        first.Text.Should().Be(RecordKeys.Issue(shared + "1", Bounded).Text, "the same identity issues the same key");
        second.Text.Should().NotBe(first.Text, "identities that share a head still get different keys");
        first.Identity.Should().Be(shared + "1");
    }

    [Fact]
    public void A_multi_byte_identity_is_measured_in_bytes()
    {
        var wide = new string('é', 60);   // 120 UTF-8 bytes in 60 characters

        Encoding.UTF8.GetByteCount(RecordKeys.Issue(wide, Bounded).Text).Should().BeLessThanOrEqualTo(100);
    }

    [Fact]
    public void A_store_cannot_declare_a_largest_key_too_small_for_a_hashed_key()
    {
        var act = () => new StoreProfile(maxKeyBytes: StoreProfile.MinimumKeyBytes - 1);

        act.Should().Throw<ArgumentOutOfRangeException>();
        new StoreProfile(maxKeyBytes: StoreProfile.MinimumKeyBytes).MaxKeyBytes.Should().Be(StoreProfile.MinimumKeyBytes);
    }
}
