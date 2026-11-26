using System;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Koan.Core;
using Koan.Mcp.Execution;
using Koan.Mcp.Options;
using Koan.Mcp.Resources;
using Koan.Web.Authorization;
using Koan.Web.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Mcp.Explorer.Hosting;

/// <summary>
/// WEB-0072 — mounts the Explorer surface on the bare MCP route (currently unclaimed): a content-negotiated
/// HTML console at <c>GET {baseRoute}</c>, the per-caller surface at <c>GET {baseRoute}/map.json</c>, the SPA
/// assets at <c>GET {baseRoute}/explorer/{**asset}</c>, and the in-process try-it at <c>POST {baseRoute}/explorer/call</c>.
/// Self-gates on <see cref="McpExplorerOptions.Enabled"/>. Works standalone — it calls the in-process executor,
/// it does NOT require the HTTP/SSE transport to be enabled.
/// </summary>
internal sealed class McpExplorerEndpointContributor : IKoanEndpointContributor
{
    private static readonly JsonSerializerOptions CompactJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // Map after the MCP edge for determinism. No path collision exists (bare {baseRoute} + /map.json + /explorer/*
    // vs the edge's /sse, /rpc, /capabilities, /health) — Order is documentation, not a dependency.
    public int Order => 100;

    public void Map(IEndpointRouteBuilder endpoints)
    {
        var services = endpoints.ServiceProvider;
        var explorer = services.GetRequiredService<IOptionsMonitor<McpExplorerOptions>>().CurrentValue;
        if (!explorer.Enabled) return;

        var mcp = services.GetRequiredService<IOptionsMonitor<McpServerOptions>>().CurrentValue;
        var baseRoute = string.IsNullOrWhiteSpace(mcp.HttpRoute) ? "/mcp" : mcp.HttpRoute.TrimEnd('/');
        if (string.IsNullOrEmpty(baseRoute)) baseRoute = "/mcp";

        // AI-0037 D-C — the bare GET {baseRoute} (the console) is now owned by the CORE, which content-negotiates and
        // delegates the HTML branch to this package's IMcpConsoleRenderer. The Explorer keeps only its sub-paths.
        endpoints.MapGet($"{baseRoute}/map.json", ServeMap).WithName("KoanMcpExplorerMap").ExcludeFromDescription();
        endpoints.MapGet($"{baseRoute}/access-map.json", ServeAccessMap).WithName("KoanMcpExplorerAccessMap").ExcludeFromDescription();
        endpoints.MapGet($"{baseRoute}/explorer/{{**asset}}", ServeAsset).WithName("KoanMcpExplorerAssets").ExcludeFromDescription();
        endpoints.MapPost($"{baseRoute}/explorer/call", ExecuteTool).WithName("KoanMcpExplorerCall").ExcludeFromDescription();
    }

    // GET {baseRoute}/map.json — the per-caller surface (anonymous-safe by construction; mirrors tools/list + doors).
    private static async Task ServeMap(HttpContext context)
    {
        var projector = context.RequestServices.GetRequiredService<McpSurfaceProjector>();
        // SEC-0015/0018: project for the principal try-it would run as, stamped with this connection's origin tier.
        var originOptions = context.RequestServices.GetService<IOptions<OriginOptions>>()?.Value ?? OriginOptions.Empty;
        var surface = projector.Project(OriginStamp.Apply(context.User, OriginResolver.FromHttpContext(context, originOptions)));
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.Headers["Vary"] = "Accept";
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.WriteAsync(surface.ToJsonString(CompactJson));
    }

    // GET {baseRoute}/access-map.json — WEB-0072 D5: the PRIVILEGED god-view (every requirement, walls included).
    // Fail-closed: served in Development, or to a caller holding the configured admin role/scope; otherwise 404
    // (so the endpoint's very existence is not disclosed to an unprivileged caller).
    private static async Task ServeAccessMap(HttpContext context)
    {
        var env = context.RequestServices.GetRequiredService<IHostEnvironment>();
        var options = context.RequestServices.GetRequiredService<IOptionsMonitor<McpExplorerOptions>>().CurrentValue;
        if (!AccessMapGate.Allowed(KoanEnv.Gate.DevelopmentOnly(env), context.User, options))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var projector = context.RequestServices.GetRequiredService<AccessMapProjector>();
        var map = projector.Project();
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.WriteAsync(map.ToJsonString(CompactJson));
    }

    private static async Task ServeAsset(HttpContext context)
    {
        var asset = context.Request.RouteValues["asset"]?.ToString();
        if (!ExplorerAssetProvider.TryGet(asset, out var content, out var contentType))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.ContentType = contentType;
        await context.Response.WriteAsync(content);
    }

    // POST {baseRoute}/explorer/call — WEB-0072 D3/D4: try-it executes IN-PROCESS as the caller (no token, no
    // proxy). Describe is anonymous-readable; execute requires a session.
    private static async Task ExecuteTool(HttpContext context)
    {
        if (context.User?.Identity?.IsAuthenticated != true)
        {
            await WriteJson(context, StatusCodes.Status401Unauthorized, new JsonObject
            {
                ["error"] = "authentication_required",
                ["message"] = "Sign in to invoke a tool.",
            });
            return;
        }

        ExecuteRequest? request;
        try
        {
            request = await context.Request.ReadFromJsonAsync<ExecuteRequest>(context.RequestAborted);
        }
        catch
        {
            request = null;
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Name))
        {
            await WriteJson(context, StatusCodes.Status400BadRequest, new JsonObject
            {
                ["error"] = "invalid_request",
                ["message"] = "A tool 'name' is required.",
            });
            return;
        }

        JsonObject? args = null;
        if (request.Arguments is JsonElement el && el.ValueKind == JsonValueKind.Object)
        {
            args = JsonObject.Create(el);
        }

        // SEC-0014: try-it runs only what the caller's MCP client could call.
        var exposure = McpExposure.Resolve(context.RequestServices.GetRequiredService<IOptions<McpServerOptions>>().Value);
        if (!McpExposure.ExposesTools(exposure))
        {
            await WriteJson(context, StatusCodes.Status403Forbidden, new JsonObject
            {
                ["error"] = McpErrorCodes.ExposureMode,
                ["message"] = $"Tools are not exposed under exposure mode '{exposure}'.",
            });
            return;
        }

        // SEC-0015: try-it is an HTTP door, so the connection decides the origin tier, as REST does; any koan:origin
        // claim the signed-in principal carries is replaced.
        var originOptions = context.RequestServices.GetService<IOptions<OriginOptions>>()?.Value ?? OriginOptions.Empty;
        var caller = OriginStamp.Apply(context.User, OriginResolver.FromHttpContext(context, originOptions));

        var executor = context.RequestServices.GetRequiredService<EndpointToolExecutor>();
        var result = await executor.Execute(request.Name!, args, context.RequestAborted, caller);

        await WriteJson(context, StatusCodes.Status200OK, new JsonObject
        {
            ["success"] = result.Success,
            ["payload"] = result.Payload?.DeepClone(),
            ["shortCircuit"] = result.ShortCircuit?.DeepClone(),
            ["warnings"] = new JsonArray(result.Warnings.Select(w => (JsonNode?)w).ToArray()),
            ["errorCode"] = result.ErrorCode,
            ["errorMessage"] = result.ErrorMessage,
        });
    }

    private static Task WriteJson(HttpContext context, int statusCode, JsonObject body)
    {
        context.Response.StatusCode = statusCode;
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.ContentType = "application/json; charset=utf-8";
        return context.Response.WriteAsync(body.ToJsonString(CompactJson));
    }

    private sealed class ExecuteRequest
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("arguments")]
        public JsonElement? Arguments { get; set; }
    }
}
