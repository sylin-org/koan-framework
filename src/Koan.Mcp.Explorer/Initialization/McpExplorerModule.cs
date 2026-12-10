using System;
using Koan.Core;
using Koan.Core.Provenance;
using Koan.Mcp.Explorer.Hosting;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Mcp.Explorer.Initialization;

/// <summary>
/// WEB-0072 — Reference = Intent: referencing <c>Koan.Mcp.Explorer</c> mounts the console. Binds the options
/// and registers <see cref="McpExplorerController"/>, which self-gates on <see cref="McpExplorerOptions.Enabled"/>.
/// </summary>
public sealed class McpExplorerModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddOptions<McpExplorerOptions>().BindConfiguration("Koan:Mcp:Explorer");
        services.AddKoanControllersFrom<McpExplorerController>();
        services.TryAddEnumerable(ServiceDescriptor.Transient<IConfigureOptions<MvcOptions>, McpExplorerRouteConvention>());
        services.TryAddSingleton<McpExplorerEnabledFilter>();
        // AI-0037 D-C — the core owns GET {baseRoute}; the Explorer plugs in its console via this seam (no longer
        // mapping the bare route itself, so there is exactly one owner of the route — no collision with Streamable).
        services.TryAddSingleton<Koan.Mcp.Hosting.IMcpConsoleRenderer, McpConsoleRenderer>();
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(module);

        var configured = configuration.GetValue<bool?>("Koan:Mcp:Explorer:Enabled");
        var enabled = configured ?? KoanEnv.Gate.DevelopmentOnly(environment);
        if (!enabled)
        {
            module.Describe(Version, "mcp.explorer: inactive");
            return;
        }

        var route = configuration["Koan:Mcp:HttpRoute"];
        route = string.IsNullOrWhiteSpace(route) ? "/mcp" : route.TrimEnd('/');
        var role = configuration["Koan:Mcp:Explorer:AdminRole"];
        var scope = configuration["Koan:Mcp:Explorer:AdminScope"];
        var accessMap = KoanEnv.Gate.DevelopmentOnly(environment)
            ? "development"
            : !string.IsNullOrWhiteSpace(role) || !string.IsNullOrWhiteSpace(scope)
                ? "admin-gated"
                : "unavailable";

        module.Describe(Version, $"mcp.explorer: {route} · access-map {accessMap}");
    }
}
