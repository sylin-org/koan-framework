using Koan.Core;
using Koan.Web.Auth.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Web.Auth.Hosting;

/// <summary>
/// The <c>/auth/dev</c> persona login must not exist outside Development (ARCH-0128): no flag unlocks it. Outside
/// Development the controller is taken out of the application model, so its routes are absent, not merely refused.
/// </summary>
internal sealed class DevAuthEndpoints(IHostEnvironment environment) : IApplicationModelConvention, IConfigureOptions<MvcOptions>
{
    public void Configure(MvcOptions options) => options.Conventions.Add(this);

    public void Apply(ApplicationModel application)
    {
        if (KoanEnv.Gate.DevelopmentOnly(environment)) return;
        foreach (var controller in application.Controllers.Where(c => c.ControllerType == typeof(DevAuthController)).ToList())
            application.Controllers.Remove(controller);
    }
}
