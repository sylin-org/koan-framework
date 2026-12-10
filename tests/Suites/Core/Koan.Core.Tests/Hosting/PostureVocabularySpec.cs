using AwesomeAssertions;
using Koan.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Core.Tests.Hosting;

/// <summary>
/// The environment name is the host's (ARCH-0158): Production is the name <c>Production</c>, as .NET hosting reads it.
/// Any other name is a lower environment, where a convenience runs and says which environment it ran in.
/// </summary>
public sealed class PostureVocabularySpec
{
    private static readonly KoanMagic Sample = new(
        Capability: "relational DDL",
        Risk: "schema changes are applied directly to whatever database the connection string points at",
        Remedy: "provision the schema out of band, or set AllowProductionDdl on the source");

    [Theory(DisplayName = "only the name Production is Production, case-insensitively")]
    [InlineData("Production")]
    [InlineData("production")]
    public void The_name_production_is_production(string name)
    {
        var posture = Posture(name);

        posture.IsProduction.Should().BeTrue();
        KoanEnv.Gate.Evaluate(Sample, posture).Should().Be(MagicVerdict.Refused);
        KoanEnv.Gate.Evaluate(Sample, new StubEnvironment(name)).Should().Be(MagicVerdict.Refused);
    }

    [Theory(DisplayName = "any other name is a lower environment, whatever the application calls it")]
    [InlineData("Test")]
    [InlineData("CI")]
    [InlineData("Staging")]
    [InlineData("QA")]
    [InlineData("UAT")]
    [InlineData("Local")]
    [InlineData("Prod")]
    public void Any_other_name_is_lower_and_announces_itself(string name)
    {
        var posture = Posture(name);

        posture.IsProduction.Should().BeFalse();
        KoanEnv.Gate.Evaluate(Sample, posture).Should().Be(MagicVerdict.AllowedWithNotice);
        KoanEnv.Gate.Evaluate(Sample, new StubEnvironment(name)).Should().Be(MagicVerdict.AllowedWithNotice);
    }

    [Fact(DisplayName = "Development runs a convenience silently")]
    public void Development_is_silent()
    {
        KoanEnv.Gate.Evaluate(Sample, Posture("development")).Should().Be(MagicVerdict.Allowed);
    }

    [Fact(DisplayName = "a refusal says how to allow it and that an unnamed host is Production")]
    public void Refusal_names_the_remedy()
    {
        var refuse = () => KoanEnv.Gate.Enforce(Sample, Posture(Environments.Production));

        refuse.Should().Throw<InvalidOperationException>()
            .WithMessage("*refuses relational DDL in Production*")
            .WithMessage("*Koan:AllowMagicInProduction=true*")
            .WithMessage("*DOTNET_ENVIRONMENT=Development*");
    }

    [Fact(DisplayName = "development-only surfaces stay absent under every name but Development")]
    public void Development_only_is_not_widened()
    {
        KoanEnv.Gate.DevelopmentOnly(Posture("Prod")).Should().BeFalse();
        KoanEnv.Gate.DevelopmentOnly(Posture("QA")).Should().BeFalse();
        KoanEnv.Gate.DevelopmentOnly(Posture("Staging")).Should().BeFalse();
    }

    private static KoanEnvironmentSnapshot Posture(string name)
        => new KoanEnvironment(new ConfigurationBuilder().Build(), new StubEnvironment(name)).Snapshot;

    private sealed class StubEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Koan.Core.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
