using Koan.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Web.Auth.Connector.Test.Infrastructure;

/// <summary>
/// Whether the local OAuth2/OIDC simulator exists in this host: one decision, made once per host from its environment
/// (ARCH-0128). It is a surface that must not exist outside Development (<c>KoanEnv.Gate.DevelopmentOnly</c>):
/// no configuration enables it in Staging, Test, CI or Production. Off, the simulator is absent: its endpoints are not
/// in the application, and its two providers are not available.
/// </summary>
public sealed class TestProviderGate(IHostEnvironment environment)
{
    /// <summary>Whether the simulator exists in this host.</summary>
    public bool Serves { get; } = KoanEnv.Gate.DevelopmentOnly(environment);

    /// <summary>Why the simulator is off, for its providers' reason; null when it serves.</summary>
    public string? Reason => Serves ? null : "the local simulator exists only in Development";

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
