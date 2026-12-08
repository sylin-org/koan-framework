using Koan.Core.Providers;
using Microsoft.Extensions.Configuration;

namespace Koan.Tests.Core.Unit.Specs.Providers;

/// <summary><c>Koan:Election:Residency</c> is one posture, read once; an unknown value is refused, never taken for the default.</summary>
public sealed class ElectionResidencySpec
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("Durable", false)]
    [InlineData("durable", false)]
    [InlineData("Memory", true)]
    [InlineData(" memory ", true)]
    public void Reads_the_posture(string? value, bool prefersMemory)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [ElectionResidency.Key] = value })
            .Build();

        ElectionResidency.From(configuration).PrefersMemory.Should().Be(prefersMemory);
    }

    [Fact]
    public void A_host_without_configuration_has_no_preference()
        => ElectionResidency.From(null).PrefersMemory.Should().BeFalse();

    [Fact]
    public void An_unknown_posture_is_refused()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [ElectionResidency.Key] = "Memroy" })
            .Build();

        FluentActions.Invoking(() => ElectionResidency.From(configuration))
            .Should().Throw<InvalidOperationException>().WithMessage("*Memroy*");
    }

    [Fact]
    public void The_key_is_outside_the_provider_elections_section()
        => ElectionResidency.Key.Should().NotStartWith("Koan:Providers");
}
