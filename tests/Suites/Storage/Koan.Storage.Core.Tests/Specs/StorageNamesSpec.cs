using AwesomeAssertions;
using Koan.Storage.Abstractions;

namespace Koan.Storage.Core.Tests.Specs;

/// <summary>The names a store declares, as the layer builds them (storage layer 3, tools T2 and T3).</summary>
public sealed class StorageNamesSpec
{
    private static readonly StorageNames Bucketed = new()
    {
        Containers = new()
        {
            MinBytes = 3,
            MaxBytes = 63,
            Casing = StorageNameCasing.Lower,
            Only = "abcdefghijklmnopqrstuvwxyz0123456789-"
        },
        Namespace = "Snap-Vault"
    };

    [Fact]
    public void A_namespaced_container_is_the_namespace_dash_the_container_in_the_stores_casing()
    {
        var name = Bucketed.Container("Photos");

        name.Value.Should().Be("snap-vault-photos");
        name.Logical.Should().Be("Photos", "the application keeps the name it gave");
    }

    [Fact]
    public void A_container_without_a_namespace_keeps_the_name_it_was_given()
    {
        var name = StorageNames.Default.Container("Docs");

        name.Value.Should().Be("Docs");
        name.Logical.Should().Be("Docs");
    }

    [Fact]
    public void A_namespaced_container_past_the_stores_limit_is_shortened_by_the_composer_and_still_fits()
    {
        var name = Bucketed.Container(new string('a', 80));

        name.Value.Length.Should().BeLessThanOrEqualTo(63);
        name.Value.Should().StartWith("snap-vault-aaa");
    }

    [Theory]
    [InlineData("under_score")]
    [InlineData("dot.ted")]
    [InlineData("sp ace")]
    public void A_container_with_a_character_the_store_refuses_is_refused(string container)
    {
        var act = () => Bucketed.Container(container);

        act.Should().Throw<ArgumentException>().WithMessage("*refuses*");
    }

    [Fact]
    public void A_container_shorter_than_the_store_takes_is_refused()
    {
        var store = Bucketed with { Namespace = null };

        var act = () => store.Container("ab");

        act.Should().Throw<ArgumentException>().WithMessage("*3 to 63*");
    }

    [Theory]
    [InlineData("a.txt")]
    [InlineData("folder/sub/a b.txt")]
    [InlineData("ünïcödé/名前.bin")]
    [InlineData(".hidden/..dots...")]
    public void A_key_inside_the_shared_grammar_is_kept_exactly(string key)
        => StorageNames.Default.Key(key).Value.Should().Be(key);

    [Fact]
    public void A_key_past_the_stores_byte_limit_is_refused_not_shortened()
    {
        var store = StorageNames.Default with { Keys = new() { MaxBytes = 8 } };

        var act = () => store.Key("123456789");

        act.Should().Throw<ArgumentException>().WithMessage("*9 bytes*");
    }

    [Fact]
    public void A_character_the_store_forbids_in_a_key_is_refused()
    {
        var store = StorageNames.Default with { Keys = new() { Forbidden = ":" } };

        var act = () => store.Key("c:drive.txt");

        act.Should().Throw<ArgumentException>().WithMessage("*':'*");
    }
}
