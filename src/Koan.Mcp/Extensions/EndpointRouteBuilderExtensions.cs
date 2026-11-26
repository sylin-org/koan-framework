using System;
using Koan.Mcp.Diagnostics;
using Koan.Mcp.Hosting;
using Koan.Mcp.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Mcp.Initialization;

internal static class McpEndpointMapping
{
    internal static IEndpointRouteBuilder MapMcpEndpoints(this IEndpointRouteBuilder endpoints)
    {
        if (endpoints is null) throw new ArgumentNullException(nameof(endpoints));

        var services = endpoints.ServiceProvider;
        var optionsMonitor = services.GetRequiredService<IOptionsMonitor<McpServerOptions>>();
        var options = optionsMonitor.CurrentValue;

        var streamableOn = options.EnableStreamableHttpTransport;
        var rendererPresent = services.GetService<IMcpConsoleRenderer>() is not null;

        if (!streamableOn && !rendererPresent)
        {
            return endpoints;
        }

        var baseRoute = string.IsNullOrWhiteSpace(options.HttpRoute) ? "/mcp" : options.HttpRoute.TrimEnd('/');
        if (string.IsNullOrEmpty(baseRoute))
        {
            baseRoute = "/mcp";
        }

        var streamable = services.GetRequiredService<StreamableHttpTransport>();

        void ApplyCors(IEndpointConventionBuilder builder)
        {
            if (options.EnableCors && options.AllowedOrigins.Length > 0)
            {
                builder.RequireCors(policy =>
                {
                    policy.WithOrigins(options.AllowedOrigins)
                          .AllowCredentials()
                          .WithHeaders("Authorization", "Content-Type", "MCP-Protocol-Version")
                          .WithMethods("GET", "POST", "OPTIONS");
                });
            }
        }

        var bareGet = endpoints.MapGet(baseRoute, context => streamable.HandleGet(context))
            .WithName("KoanMcpBareGet")
            .ExcludeFromDescription();
        ApplyCors(bareGet);

        if (streamableOn)
        {
            var capabilityReporter = services.GetService<IMcpCapabilityReporter>();
            var group = endpoints.MapGroup(baseRoute);
            ApplyCors(group);

            if (options.RequireAuthentication) group.RequireAuthorization();
            group.AddEndpointFilter(async (efic, next) =>
                efic.HttpContext.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult is { Failure: not null }
                    ? (object?)Results.Challenge()
                    : await next(efic));

            group.MapPost("", context => streamable.HandlePost(context))
                .WithName("KoanMcpStreamablePost")
                .WithMetadata(new ProducesResponseTypeAttribute(typeof(void), StatusCodes.Status200OK, "application/json"));

            if (options.PublishCapabilityEndpoint && capabilityReporter is not null)
            {
                group.MapGet("capabilities", async context =>
                {
                    var document = await capabilityReporter.GetCapabilitiesFor(StreamableHttpTransport.RequestPrincipal(context), context.RequestAborted);
                    await context.Response.WriteAsJsonAsync(document, cancellationToken: context.RequestAborted);
                })
                .WithName("KoanMcpCapabilities")
                .WithMetadata(new ProducesResponseTypeAttribute(typeof(McpCapabilityDocument), StatusCodes.Status200OK, "application/json"));
            }

            group.MapGet("health", context =>
            {
                var registry = services.GetService<McpEntityRegistry>();
                var payload = new
                {
                    status = "ok",
                    entities = registry?.Registrations.Count ?? 0
                };

                return context.Response.WriteAsJsonAsync(payload, cancellationToken: context.RequestAborted);
            })
            .WithName("KoanMcpHealth")
            .WithMetadata(new ProducesResponseTypeAttribute(typeof(object), StatusCodes.Status200OK, "application/json"))
            .ExcludeFromDescription();
        }

        return endpoints;
    }
}
