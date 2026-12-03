using AwesomeAssertions;
using Koan.Storage.Keys;

namespace Koan.Storage.Core.Tests.Specs;

/// <summary>
/// The tenant particle on a blob key (ST6a, owner ruling 2026-12-03): every store keys in lower case, so the particle
/// is an injective lower-case form of the segmentation value. Nothing decodes it, so only injectivity and the
/// lower-case fixed point are proved.
/// </summary>
public sealed class StorageKeyParticleFormatterSpec
{
    private static string? Format(string? value) => StorageKeyParticleFormatter.Instance.Format(value);

    [Theory]
    [InlineData("acme", "acme")]
    [InlineData("Acme", "!acme")]
    [InlineData("ACME", "!a!c!m!e")]
    [InlineData("a!b", "a!!b")]
    [InlineData("tenant-42_x", "tenant-42_x")]
    [InlineData("\u212A", "!~00212a")]
    [InlineData("\U00010400", "!\U00010428")]
    public void A_value_is_emitted_in_its_injective_lower_case_form(string value, string particle)
        => Format(value).Should().Be(particle);

    [Fact]
    public void Different_values_never_share_a_particle_and_every_particle_is_its_own_lower_case()
    {
        string[] values =
        [
            "acme", "Acme", "aCme", "ACME", "!acme", "!Acme", "!!acme", "a!b", "a!!b", "A!b", "a!B",
            "K", "k", "\u212A", "!k", "!~00212a", "I", "i", "\u0130", "\u0131", "\U00010400", "\U00010428",
            "\u00C9cole", "\u00E9cole", "\u00DF", "SS", "ss"
        ];

        var particles = values.Select(value => Format(value)!).ToList();

        particles.Should().OnlyHaveUniqueItems();
        particles.Should().OnlyContain(particle => particle == particle.ToLowerInvariant());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void An_absent_value_omits_the_particle(string? value) => Format(value).Should().BeNull();

    [Theory]
    [InlineData(".hidden")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a..b")]
    [InlineData("a\u0001b")]
    public void A_value_that_could_escape_its_prefix_is_refused(string value)
        => ((Action)(() => Format(value))).Should().Throw<InvalidOperationException>();
}
