using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Hosting.App;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Core.Tests.Hosting;

/// <summary>
/// Posture is a closed vocabulary (ARCH-0154): a host that misnames Production gets Production, and the refusal says
/// how to correct the name.
/// </summary>
public sealed class PostureVocabularySpec
{
    private static readonly KoanMagic Sample = new(
        Capability: "relational DDL",
        Risk: "schema changes are applied directly to whatever database the connection string points at",
        Remedy: "provision the schema out of band, or set AllowProductionDdl on the source");

    [Theory(DisplayName = "an unrecognised or absent environment name is Production")]
    [InlineData("Prod")]
    [InlineData("Live")]
    [InlineData("prd")]
    [InlineData("")]
    public void Unrecognised_or_absent_name_is_production(string name)
    {
        var posture = Posture(name);

        posture.IsProduction.Should().BeTrue();
        KoanEnv.Gate.Evaluate(Sample, posture).Should().Be(MagicVerdict.Refused);
        KoanEnv.Gate.Evaluate(Sample, new StubEnvironment(name)).Should().Be(MagicVerdict.Refused);
    }

    [Theory(DisplayName = "the recognised lower environments match case-insensitively")]
    [InlineData("development")]
    [InlineData("TEST")]
    [InlineData("ci")]
    [InlineData("staging")]
    public void Recognised_lower_names_stay_lower(string name)
    {
        var posture = Posture(name);

        posture.IsProduction.Should().BeFalse();
        posture.Posture.Should().Be("recognised");
        KoanEnv.Gate.Allows(Sample, posture).Should().BeTrue();
    }

    [Fact(DisplayName = "a name listed under Koan:Environment:Lower is a lower environment")]
    public void Declared_name_is_lower()
    {
        var posture = Posture("QA", ["QA", "UAT"]);

        posture.IsProduction.Should().BeFalse();
        posture.Posture.Should().Be("declared lower");
        KoanEnv.Gate.Evaluate(Sample, posture).Should().Be(MagicVerdict.AllowedWithNotice);
    }

    [Fact(DisplayName = "a declared name is lower through the injected host environment of the host in flow")]
    public void Declared_name_is_lower_through_the_injected_environment()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Koan:Environment:Lower:0"] = "QA" })
            .Build();
        var environment = new StubEnvironment("QA");
        using var provider = new ServiceCollection()
            .AddSingleton(new KoanEnvironment(configuration, environment))
            .BuildServiceProvider();
        using var flow = AppHost.PushScope(provider);

        KoanEnv.Gate.Evaluate(Sample, environment).Should().Be(MagicVerdict.AllowedWithNotice);
        KoanEnv.Gate.Evaluate(Sample, new StubEnvironment("UAT")).Should().Be(MagicVerdict.Refused);
    }

    [Fact(DisplayName = "an injected name no host declared is Production")]
    public void Undeclared_injected_name_is_production()
    {
        KoanEnv.Gate.Evaluate(Sample, new StubEnvironment("QA")).Should().Be(MagicVerdict.Refused);
    }

    [Fact(DisplayName = "a comma-separated declaration, as an environment variable carries it, is a list")]
    public void Declaration_binds_from_one_comma_separated_value()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Koan:Environment:Lower"] = "QA, UAT" })
            .Build();

        new KoanEnvironment(configuration, new StubEnvironment("UAT")).Snapshot.IsProduction.Should().BeFalse();
    }

    [Fact(DisplayName = "a declared name does not make Production lower")]
    public void Declaring_production_does_not_lower_it()
    {
        Posture(Environments.Production, ["Production"]).IsProduction.Should().BeTrue();
    }

    [Fact(DisplayName = "the posture reports how it was reached")]
    public void Posture_is_reported()
    {
        Posture("Prod").Posture.Should().Be("unrecognised, treated as Production");
        Posture("").Posture.Should().Be("absent, treated as Production");
        Posture(Environments.Production).Posture.Should().Be("recognised");
    }

    [Fact(DisplayName = "a refusal under an unrecognised name states the name and both corrections")]
    public void Refusal_names_the_remedy()
    {
        var refuse = () => KoanEnv.Gate.Enforce(Sample, Posture("Prod"));

        refuse.Should().Throw<InvalidOperationException>()
            .WithMessage("*refuses relational DDL in Production*")
            .WithMessage("*'Prod' is not a recognised name*")
            .WithMessage("*Development, Test, CI or Staging*")
            .WithMessage("*Koan:Environment:Lower*")
            .WithMessage("*Koan:AllowMagicInProduction=true*");
    }

    [Fact(DisplayName = "a refusal with no environment name says so")]
    public void Refusal_names_the_absent_name()
    {
        var refuse = () => KoanEnv.Gate.Enforce(Sample, Posture(""));

        refuse.Should().Throw<InvalidOperationException>().WithMessage("*No environment name is set*");
    }

    [Fact(DisplayName = "development-only surfaces stay absent under an unrecognised name")]
    public void Development_only_is_not_widened()
    {
        KoanEnv.Gate.DevelopmentOnly(Posture("Prod")).Should().BeFalse();
        KoanEnv.Gate.DevelopmentOnly(Posture("QA", ["QA"])).Should().BeFalse();
    }

    private static KoanEnvironmentSnapshot Posture(string name, params string[] lower)
    {
        var settings = new Dictionary<string, string?>();
        for (var i = 0; i < lower.Length; i++) settings[$"Koan:Environment:Lower:{i}"] = lower[i];

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        return new KoanEnvironment(configuration, new StubEnvironment(name)).Snapshot;
    }

    private sealed class StubEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Koan.Core.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
