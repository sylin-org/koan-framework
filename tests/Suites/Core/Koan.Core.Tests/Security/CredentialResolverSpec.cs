using Koan.Core.Security;
using Microsoft.Extensions.Configuration;

namespace Koan.Core.Tests.Security;

/// <summary>The credential resolver of core 5.6 of the adapter-convergence specs.</summary>
public sealed class CredentialResolverSpec
{
    // Names no real environment sets, so the environment half of Configuration.Read finds nothing and the
    // configuration below stands in for the variable.
    private const string Primary = "KOAN_SPEC_CREDENTIAL_PRIMARY";
    private const string Alias = "KOAN_SPEC_CREDENTIAL_ALIAS";

    [Fact]
    public void The_first_declared_source_that_supplies_a_value_wins()
    {
        var configuration = Configure((Alias, "from-alias"), (Primary, "from-primary"));
        var resolver = new CredentialResolver()
            .FromOptions("Koan:Spec:ApiKey", value: null)
            .FromEnvironment(Primary, Alias)
            .FromDiscovery("emulator", "from-discovery");

        resolver.TryResolve(configuration, out var secret, out var source).Should().BeTrue();

        source.Should().Be(Primary);
        secret!.Reveal().Should().Be("from-primary");
    }

    [Fact]
    public void An_options_value_declared_first_is_preferred_over_the_environment()
    {
        var configuration = Configure((Primary, "from-primary"));
        var resolver = new CredentialResolver()
            .FromOptions("Koan:Spec:ApiKey", "from-options")
            .FromEnvironment(Primary);

        resolver.TryResolve(configuration, out var secret, out var source).Should().BeTrue();

        source.Should().Be("Koan:Spec:ApiKey");
        secret!.Reveal().Should().Be("from-options");
    }

    [Fact]
    public void Blank_values_are_absent_and_later_sources_are_tried()
    {
        var configuration = Configure((Primary, "   "), (Alias, "from-alias"));
        var resolver = new CredentialResolver()
            .FromOptions("Koan:Spec:ApiKey", "")
            .FromEnvironment(Primary, Alias);

        resolver.TryResolve(configuration, out var secret, out var source).Should().BeTrue();

        source.Should().Be(Alias);
        secret!.Reveal().Should().Be("from-alias");
    }

    [Fact]
    public void A_value_adopted_from_discovery_is_used_when_nothing_earlier_supplies_one()
    {
        var resolver = new CredentialResolver()
            .FromEnvironment(Primary)
            .FromDiscovery("azurite", "emulator-key");

        resolver.TryResolve(Configure(), out var secret, out var source).Should().BeTrue();

        source.Should().Be("azurite");
        secret!.Reveal().Should().Be("emulator-key");
    }

    [Fact]
    public void A_file_supplies_its_presence_without_a_value()
    {
        var path = Path.Combine(Path.GetTempPath(), $"koan-credential-{Guid.NewGuid():N}.json");
        var resolver = new CredentialResolver().FromEnvironment(Primary).FromFile(path);

        resolver.TryResolve(Configure(), out _, out _).Should().BeFalse("the file does not exist yet");

        File.WriteAllText(path, "{}");
        try
        {
            resolver.TryResolve(Configure(), out var secret, out var source).Should().BeTrue();
            source.Should().Be(path);
            secret.Should().BeNull("Koan never reads a file whose owner holds the credential");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Nothing_found_reports_no_source_and_lists_where_it_looked()
    {
        var resolver = new CredentialResolver()
            .FromOptions("Koan:Spec:ApiKey", null)
            .FromEnvironment(Primary, Alias);

        resolver.TryResolve(Configure(), out var secret, out var source).Should().BeFalse();

        secret.Should().BeNull();
        source.Should().BeNull();
        resolver.Need.Should().Be(CredentialNeed.Required);
        resolver.Sources.Should().Equal("Koan:Spec:ApiKey", Primary, Alias);
    }

    [Fact]
    public void None_expected_finds_nothing_and_takes_no_source()
    {
        var resolver = CredentialResolver.NoneExpected;

        resolver.Need.Should().Be(CredentialNeed.None);
        resolver.TryResolve(Configure((Primary, "ignored")), out var secret, out var source).Should().BeFalse();
        secret.Should().BeNull();
        source.Should().BeNull();
        resolver.Sources.Should().BeEmpty();

        var declare = () => resolver.FromEnvironment(Primary);
        declare.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Optional_keeps_its_need_as_sources_are_declared()
    {
        var resolver = CredentialResolver.Optional.FromOptions("Koan:Spec:ApiKey", null).FromEnvironment(Primary);

        resolver.Need.Should().Be(CredentialNeed.Optional);
        resolver.Sources.Should().Equal("Koan:Spec:ApiKey", Primary);
        resolver.TryResolve(Configure(), out _, out _).Should().BeFalse();
        resolver.TryResolve(Configure((Primary, "found")), out var secret, out var source).Should().BeTrue();
        (secret == new Secret("found")).Should().BeTrue();
        source.Should().Be(Primary);
    }

    [Fact]
    public void Declaring_a_source_returns_a_new_resolver()
    {
        var empty = new CredentialResolver();
        var declared = empty.FromEnvironment(Primary);

        empty.Sources.Should().BeEmpty();
        declared.Sources.Should().Equal(Primary);
    }

    private static IConfiguration Configure(params (string Key, string Value)[] values)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)))
            .Build();
}
