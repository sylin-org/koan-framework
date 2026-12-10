using AwesomeAssertions;
using Koan.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Core.Tests.Hosting;

/// <summary>
/// The law every capability gate follows, pinned once here so no call site has to re-derive it: Production is
/// the gate, not Development. Each of these cases corresponds to a real drift found in the tree — Staging
/// blocked as if it were Production, and a documented escape hatch no call site consulted.
/// </summary>
public sealed class EnvironmentGateSpec
{
    private static readonly KoanMagic Sample = new(
        Capability: "relational DDL",
        Risk: "schema changes are applied directly to whatever database the connection string points at",
        Remedy: "provision the schema out of band, or set AllowProductionDdl on the source");

    [Theory(DisplayName = "every environment below Production runs the convenience")]
    [InlineData("Development", MagicVerdict.Allowed)]
    [InlineData("Staging", MagicVerdict.AllowedWithNotice)]
    [InlineData("Test", MagicVerdict.AllowedWithNotice)]
    [InlineData("CI", MagicVerdict.AllowedWithNotice)]
    public void Below_production_the_convenience_runs(string environment, MagicVerdict expected)
    {
        // Gating on IsDevelopment() instead would refuse Test, Staging and CI, which is a functionality block
        // wearing a safety rail's clothes.
        KoanEnv.Gate.Evaluate(Sample, Env(environment)).Should().Be(expected);
        KoanEnv.Gate.Allows(Sample, Env(environment)).Should().BeTrue();
    }

    [Fact(DisplayName = "Production refuses without consent")]
    public void Production_refuses_without_consent()
    {
        KoanEnv.Gate.Evaluate(Sample, Env(Environments.Production)).Should().Be(MagicVerdict.Refused);
        KoanEnv.Gate.Allows(Sample, Env(Environments.Production)).Should().BeFalse();
    }

    [Fact(DisplayName = "the capability's own consent unlocks Production")]
    public void Capability_consent_unlocks_production()
    {
        var consented = Sample with { Consent = true };

        KoanEnv.Gate.Evaluate(consented, Env(Environments.Production))
            .Should().Be(MagicVerdict.AllowedByConsent);
    }

    [Fact(DisplayName = "a refusal names the capability, the risk, the remedy, and the escape hatch")]
    public void Refusal_explains_itself()
    {
        var refuse = () => KoanEnv.Gate.Enforce(Sample, Env(Environments.Production));

        // A refusal an operator cannot act on is just an outage. Each clause earns its place.
        refuse.Should().Throw<InvalidOperationException>()
            .WithMessage("*refuses relational DDL in Production*")
            .WithMessage("*connection string points at*")
            .WithMessage("*AllowProductionDdl*")
            .WithMessage("*Koan:AllowMagicInProduction=true*");
    }

    [Fact(DisplayName = "Enforce lets every non-Production environment through")]
    public void Enforce_is_silent_below_production()
    {
        var run = () => KoanEnv.Gate.Enforce(Sample, Env(Environments.Staging));
        run.Should().NotThrow();
    }

    [Fact(DisplayName = "Announce reports refusal instead of throwing")]
    public void Announce_never_throws()
    {
        KoanEnv.Gate.Announce(Sample, logger: null, environment: Env(Environments.Production))
            .Should().BeFalse("skipping is a coherent outcome for a discovery-shaped convenience");
        KoanEnv.Gate.Announce(Sample, logger: null, environment: Env(Environments.Staging))
            .Should().BeTrue();
    }

    [Fact(DisplayName = "an explicit environment without consent refuses whatever the flow's host consents to")]
    public void Explicit_environment_owns_the_decision()
    {
        using var consenting = Host(Environments.Production, allowMagicInProduction: true);
        using (Koan.Core.Hosting.App.AppHost.PushScope(consenting))
        {
            KoanEnv.Gate.Evaluate(Sample).Should().Be(MagicVerdict.AllowedByConsent, "the argument-less gate reads the flow's host");
            KoanEnv.Gate.Evaluate(Sample, Env(Environments.Production)).Should().Be(MagicVerdict.Refused);
            KoanEnv.Gate.Evaluate(Sample, Env(Environments.Production), allowMagicInProduction: true)
                .Should().Be(MagicVerdict.AllowedByConsent);
        }
    }

    [Fact(DisplayName = "a host's posture carries its environment and its consent together")]
    public void Host_posture_decides_for_that_host_only()
    {
        var consenting = new KoanEnvironment(Settings(allowMagicInProduction: true), Env(Environments.Production)).Snapshot;
        var strict = new KoanEnvironment(Settings(allowMagicInProduction: false), Env(Environments.Production)).Snapshot;
        var staging = new KoanEnvironment(Settings(allowMagicInProduction: false), Env(Environments.Staging)).Snapshot;

        KoanEnv.Gate.Evaluate(Sample, consenting).Should().Be(MagicVerdict.AllowedByConsent);
        KoanEnv.Gate.Evaluate(Sample, strict).Should().Be(MagicVerdict.Refused);
        KoanEnv.Gate.Evaluate(Sample, staging).Should().Be(MagicVerdict.AllowedWithNotice);

        var refuse = () => KoanEnv.Gate.Enforce(Sample, strict);
        refuse.Should().Throw<InvalidOperationException>().WithMessage("*refuses relational DDL in Production*");
        KoanEnv.Gate.Announce(Sample, strict).Should().BeFalse();
        KoanEnv.Gate.Announce(Sample, consenting).Should().BeTrue();
    }

    [Fact(DisplayName = "development-only surfaces exist only in Development")]
    public void Development_only_is_exclusive_to_development()
    {
        KoanEnv.Gate.DevelopmentOnly(Env(Environments.Development)).Should().BeTrue();
        KoanEnv.Gate.DevelopmentOnly(Env(Environments.Staging)).Should().BeFalse();
        KoanEnv.Gate.DevelopmentOnly(Env(Environments.Production)).Should().BeFalse();
    }

    private static IHostEnvironment Env(string name) => new StubEnvironment(name);

    private static IConfiguration Settings(bool allowMagicInProduction) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Koan:AllowMagicInProduction"] = allowMagicInProduction ? "true" : "false"
        })
        .Build();

    private static ServiceProvider Host(string environment, bool allowMagicInProduction)
    {
        var services = new ServiceCollection();
        services.AddSingleton(Settings(allowMagicInProduction));
        services.AddSingleton(Env(environment));
        services.AddKoanCore();
        return services.BuildServiceProvider();
    }

    private sealed class StubEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Koan.Core.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
