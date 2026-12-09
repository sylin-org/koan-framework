using AwesomeAssertions;
using Koan.Core.Naming;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core.Model;
using Koan.Data.Core.Naming;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Naming;

/// <summary>
/// The issuer under a store's name grammar (data 6, Names): a name past the grammar's byte limit is issued in the
/// hashed form (a readable prefix, the separator, an 8-character hash), the same on every run, and two different long
/// names never collide. A name within the limit is issued as composed.
/// </summary>
public sealed class NameLimitsSpec
{
    private sealed class Doc : Entity { }

    private static readonly NameGrammar Limit = new() { MaxBytes = 63 };

    private static StorageNamingCapability Limited(string anchor) => new() { NameOverride = _ => anchor };

    [Fact]
    public void A_name_past_the_limit_is_issued_hashed_and_the_same_on_every_run()
    {
        var issued = StorageNameGenerator.Compose(typeof(Doc), partition: null, Limited(new string('a', 100)), Limit);

        // Pinned literal: the hash is SHA-256 of the whole composed name, so it never depends on the process.
        issued.Value.Should().Be(new string('a', 54) + "#28165978");
        System.Text.Encoding.UTF8.GetByteCount(issued.Value).Should().Be(63);
    }

    [Fact]
    public void Two_different_long_names_do_not_collide()
    {
        var first = StorageNameGenerator.Compose(typeof(Doc), null, Limited(new string('a', 100)), Limit);
        var second = StorageNameGenerator.Compose(typeof(Doc), null, Limited(new string('a', 99) + "b"), Limit);

        first.Should().NotBe(second);
        second.Value.Should().Be(new string('a', 54) + "#ec1a833c");
    }

    [Fact]
    public void A_name_within_the_limit_is_issued_as_composed()
        => StorageNameGenerator.Compose(typeof(Doc), "p1", Limited("orders"), Limit).Value.Should().Be("orders#p1");
}

/// <summary>
/// R40: one precedence for an Entity's storage name. <c>[Storage(Name)]</c> wins over <c>[StorageName]</c>; when both
/// are declared with different names, the descriptor records one warning naming the Entity and the name used, and the
/// Entity serves under that name.
/// </summary>
public sealed class StorageNamePrecedenceSpec
{
    [Storage(Name = "declared")]
    [StorageName("shortcut")]
    public sealed class TwoNames : Entity { }

    [Storage(Name = "same")]
    [StorageName("same")]
    public sealed class SameName : Entity { }

    [Fact]
    public void Storage_name_wins_and_two_different_names_warn_once()
    {
        var descriptor = EntityDescriptor.For(typeof(TwoNames));

        descriptor.Storage!.Name.Should().Be("declared");
        descriptor.Warnings.Should().ContainSingle()
            .Which.Should().Contain(nameof(TwoNames)).And.Contain("'declared' is used");
        StorageNameGenerator.Anchor(typeof(TwoNames), StorageNamingStyle.EntityType, "_", NameCasing.AsIs)
            .Should().Be("declared");
    }

    [Fact]
    public void The_same_name_twice_does_not_warn()
        => EntityDescriptor.For(typeof(SameName)).Warnings.Should().BeEmpty();
}
