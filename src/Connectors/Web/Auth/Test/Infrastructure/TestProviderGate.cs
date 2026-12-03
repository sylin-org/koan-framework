using Koan.Core;
using Koan.Web.Auth.Connector.Test.Options;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using KoanConfiguration = Koan.Core.Infrastructure.Constants.Configuration.Koan;

namespace Koan.Web.Auth.Connector.Test.Infrastructure;

/// <summary>
/// Whether the local OAuth2/OIDC simulator exists in this host: one decision, made once per host from its environment
/// and configuration (ARCH-0128). Development: on. Staging, Test, CI: on when
/// <c>Koan:Web:Auth:TestProvider:Enabled=true</c>. Production: on only when enabled and the <see cref="Magic"/> is
/// unlocked by <c>Koan:AllowMagicInProduction</c>, and then the host warns at boot. Off, the simulator is absent: its
/// endpoints are not in the application, and its two providers are not available.
/// </summary>
public sealed class TestProviderGate
{
    /// <summary>The convenience the simulator is: sign-in with any persona against a default client.</summary>
    public static readonly KoanMagic Magic = new(
        Capability: "the local OAuth2/OIDC test provider",
        Risk: "anyone who reaches the application can sign in as any persona, with any roles, through the default "
            + "test-client / test-secret credentials.",
        Remedy: $"set {TestProviderOptions.SectionPath}:Enabled=true only on a host that is not serving real users");

    public TestProviderGate(IOptions<TestProviderOptions> options, IHostEnvironment environment, IConfiguration configuration)
        : this(options.Value.Enabled, environment, configuration) { }

    /// <summary>The decision for a host whose <c>Enabled</c> is <paramref name="enabled"/>.</summary>
    public TestProviderGate(bool enabled, IHostEnvironment environment, IConfiguration configuration)
    {
        Verdict = KoanEnv.Gate.Evaluate(Magic, environment, configuration.GetValue<bool?>(KoanConfiguration.AllowMagicInProduction));
        Serves = Verdict == MagicVerdict.Allowed || (enabled && Verdict != MagicVerdict.Refused);
    }

    /// <summary>Where the magic stands in this host's environment.</summary>
    public MagicVerdict Verdict { get; }

    /// <summary>Whether the simulator exists in this host.</summary>
    public bool Serves { get; }

    /// <summary>Why the simulator is off, for its providers' reason; null when it serves.</summary>
    public string? Reason => Serves ? null
        : Verdict == MagicVerdict.Refused
            ? $"the local simulator is off in Production; set {TestProviderOptions.SectionPath}:Enabled=true and {KoanConfiguration.AllowMagicInProduction}=true to accept it"
            : $"the local simulator is off outside Development; set {TestProviderOptions.SectionPath}:Enabled=true to enable it";

    /// <summary>Takes the simulator's controllers out of the application when it does not serve.</summary>
    internal sealed class Endpoints(TestProviderGate gate) : IApplicationModelConvention, IConfigureOptions<MvcOptions>
    {
        public void Configure(MvcOptions options) => options.Conventions.Add(this);

        public void Apply(ApplicationModel application)
        {
            if (gate.Serves) return;
            var simulator = typeof(TestProviderGate).Assembly;
            foreach (var controller in application.Controllers.Where(c => c.ControllerType.Assembly == simulator).ToList())
                application.Controllers.Remove(controller);
        }
    }
}
