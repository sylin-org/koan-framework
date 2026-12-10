using System;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Koan.Core;
using Koan.Mcp.Execution;
using Koan.Mcp.Hosting;
using Koan.Mcp.Options;
using Koan.Mcp.Resources;
using Koan.Web.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Mcp.Explorer.Hosting;

/// <summary>
/// WEB-0072 / P0 #13 — mounts the Explorer surface as an MVC controller bound dynamically to
/// <see cref="McpServerOptions.HttpRoute"/> via <see cref="McpExplorerRouteConvention"/> and gated
/// on <see cref="McpExplorerOptions.Enabled"/> via <see cref="McpExplorerEnabledFilter"/>.
/// In-process tool invocation routes through <see cref="McpRpcHandler.CallToolFor"/> so entity tools,
/// <c>[Tool]</c> route tools, <c>[McpTool]</c> custom tools, <c>Mcp.Operations</c> tools, and <c>read</c>
/// execute identically to the MCP protocol edge.
/// </summary>
[Open("MCP Explorer endpoints enforce per-caller surface projection, AccessMapGate, or authenticated session checks in-action.")]
[ApiExplorerSettings(IgnoreApi = true)]
[ServiceFilter(typeof(McpExplorerEnabledFilter))]
[Route("mcp")]
public sealed class McpExplorerController : ControllerBase
{
    private static readonly JsonSerializerOptions CompactJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly McpSurfaceProjector _surfaceProjector;
    private readonly AccessMapProjector _accessMapProjector;
    private readonly McpServer _server;
    private readonly IOptionsMonitor<McpServerOptions> _mcpOptions;
    private readonly IOptionsMonitor<McpExplorerOptions> _explorerOptions;
    private readonly IHostEnvironment _environment;
    private readonly IOptions<OriginOptions>? _originOptions;

    public McpExplorerController(
        McpSurfaceProjector surfaceProjector,
        AccessMapProjector accessMapProjector,
        McpServer server,
        IOptionsMonitor<McpServerOptions> mcpOptions,
        IOptionsMonitor<McpExplorerOptions> explorerOptions,
        IHostEnvironment environment,
        IOptions<OriginOptions>? originOptions = null)
    {
        _surfaceProjector = surfaceProjector ?? throw new ArgumentNullException(nameof(surfaceProjector));
        _accessMapProjector = accessMapProjector ?? throw new ArgumentNullException(nameof(accessMapProjector));
        _server = server ?? throw new ArgumentNullException(nameof(server));
        _mcpOptions = mcpOptions ?? throw new ArgumentNullException(nameof(mcpOptions));
        _explorerOptions = explorerOptions ?? throw new ArgumentNullException(nameof(explorerOptions));
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _originOptions = originOptions;
    }

    // GET {baseRoute}/map.json — the per-caller surface (anonymous-safe by construction; mirrors tools/list + doors).
    [HttpGet("map.json")]
    public IActionResult ServeMap()
    {
        var originOptions = _originOptions?.Value ?? OriginOptions.Empty;
        var caller = OriginStamp.Apply(User, OriginResolver.FromHttpContext(HttpContext, originOptions));
        var surface = _surfaceProjector.Project(caller);
        Response.Headers["Vary"] = "Accept";
        return JsonStatus(StatusCodes.Status200OK, surface);
    }

    // GET {baseRoute}/access-map.json — WEB-0072 D5: the PRIVILEGED god-view (every requirement, walls included).
    // Fail-closed: served in Development, or to a caller holding the configured admin role/scope; otherwise 404.
    [HttpGet("access-map.json")]
    public IActionResult ServeAccessMap()
    {
        if (!AccessMapGate.Allowed(KoanEnv.Gate.DevelopmentOnly(_environment), User, _explorerOptions.CurrentValue))
        {
            return NotFound();
        }

        var map = _accessMapProjector.Project();
        return JsonStatus(StatusCodes.Status200OK, map);
    }

    [HttpGet("explorer/{**asset}")]
    public IActionResult ServeAsset(string? asset)
    {
        if (!ExplorerAssetProvider.TryGet(asset, out var content, out var contentType))
        {
            return NotFound();
        }

        Response.Headers["Cache-Control"] = "no-store";
        return Content(content, contentType);
    }

    // POST {baseRoute}/explorer/call — WEB-0072 D3/D4: try-it executes IN-PROCESS as the caller via McpRpcHandler.
    [HttpPost("explorer/call")]
    public async Task<IActionResult> ExecuteTool()
    {
        if (User?.Identity?.IsAuthenticated != true)
        {
            return JsonStatus(StatusCodes.Status401Unauthorized, new JsonObject
            {
                ["error"] = "authentication_required",
                ["message"] = "Sign in to invoke a tool.",
            });
        }

        // Try-it is a door of its own: the transport's DNS-rebinding guard (Host and Origin) holds here too.
        if (!StreamableHttpTransport.OriginAllowed(HttpContext, _mcpOptions.CurrentValue))
        {
            return JsonStatus(StatusCodes.Status403Forbidden, new JsonObject
            {
                ["error"] = "origin_not_allowed",
                ["message"] = "The request's Host or Origin is not this application's. Call from the application's own address, or list the origin in Koan:Mcp:AllowedOrigins.",
            });
        }

        ExecuteRequest? request;
        try
        {
            request = await HttpContext.Request.ReadFromJsonAsync<ExecuteRequest>(HttpContext.RequestAborted);
        }
        catch
        {
            request = null;
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Name))
        {
            return JsonStatus(StatusCodes.Status400BadRequest, new JsonObject
            {
                ["error"] = "invalid_request",
                ["message"] = "A tool 'name' is required.",
            });
        }

        // SEC-0014: try-it runs only what the caller's MCP client could call.
        var exposure = McpExposure.Resolve(_mcpOptions.CurrentValue);
        if (!McpExposure.ExposesTools(exposure))
        {
            return JsonStatus(StatusCodes.Status403Forbidden, new JsonObject
            {
                ["error"] = McpErrorCodes.ExposureMode,
                ["message"] = $"Tools are not exposed under exposure mode '{exposure}'.",
            });
        }

        JsonObject? args = null;
        if (request.Arguments is JsonElement el && el.ValueKind == JsonValueKind.Object)
        {
            args = JsonObject.Create(el);
        }

        // SEC-0015: try-it is an HTTP door, so the connection decides the origin tier, as REST does; any koan:origin
        // claim the signed-in principal carries is replaced.
        var originOptions = _originOptions?.Value ?? OriginOptions.Empty;
        var caller = OriginStamp.Apply(User, OriginResolver.FromHttpContext(HttpContext, originOptions));

        var callResult = await _server.CreateHandler().CallToolFor(
            new McpRpcHandler.ToolsCallParams { Name = request.Name!, Arguments = args },
            caller,
            HttpContext.RequestAborted);

        var payload = callResult.IsError ? null : ExtractSuccessPayload(callResult);
        var shortCircuit = callResult.Meta?["shortCircuit"]?.DeepClone();
        var warnings = (callResult.Meta?["warnings"] as JsonArray)?.DeepClone() as JsonArray ?? new JsonArray();
        var errorCode = callResult.IsError
            ? callResult.Meta?["errorCode"] is JsonValue errorCodeValue && errorCodeValue.TryGetValue<string>(out var code)
                ? code
                : McpErrorCodes.ExecutionError
            : null;
        var errorMessage = callResult.IsError
            ? callResult.Content.FirstOrDefault()?.Text ?? "Tool execution failed."
            : null;

        return JsonStatus(StatusCodes.Status200OK, new JsonObject
        {
            ["success"] = !callResult.IsError,
            ["payload"] = payload,
            ["shortCircuit"] = shortCircuit,
            ["warnings"] = warnings,
            ["errorCode"] = errorCode,
            ["errorMessage"] = errorMessage,
        });
    }

    private static JsonNode? ExtractSuccessPayload(McpRpcHandler.CallToolResult result)
    {
        if (result.StructuredContent is not null)
        {
            return result.StructuredContent.DeepClone();
        }

        var text = result.Content.FirstOrDefault()?.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return JsonValue.Create(text);
        }
    }

    private ContentResult JsonStatus(int statusCode, JsonObject body)
    {
        Response.Headers["Cache-Control"] = "no-store";
        return new ContentResult
        {
            StatusCode = statusCode,
            ContentType = "application/json; charset=utf-8",
            Content = body.ToJsonString(CompactJson),
        };
    }

    private sealed class ExecuteRequest
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("arguments")]
        public JsonElement? Arguments { get; set; }
    }
}

/// <summary>
/// Binds <see cref="McpExplorerController"/>'s route prefix dynamically to <see cref="McpServerOptions.HttpRoute"/>
/// (default <c>"mcp"</c>).
/// </summary>
internal sealed class McpExplorerRouteConvention(IOptionsMonitor<McpServerOptions> mcpOptions)
    : IApplicationModelConvention, IConfigureOptions<MvcOptions>
{
    public void Configure(MvcOptions options) => options.Conventions.Add(this);

    public void Apply(ApplicationModel application)
    {
        var raw = mcpOptions.CurrentValue.HttpRoute;
        var baseRoute = string.IsNullOrWhiteSpace(raw) ? "mcp" : raw.Trim().Trim('/');
        if (string.IsNullOrEmpty(baseRoute)) baseRoute = "mcp";

        foreach (var controller in application.Controllers)
        {
            if (controller.ControllerType != typeof(McpExplorerController)) continue;

            controller.ApiExplorer.IsVisible = false;
            if (controller.Selectors.Count == 0)
            {
                controller.Selectors.Add(new SelectorModel());
            }

            foreach (var selector in controller.Selectors)
            {
                selector.AttributeRouteModel = new AttributeRouteModel(new RouteAttribute(baseRoute));
            }
        }
    }
}

/// <summary>
/// Returns <c>404 Not Found</c> for all <see cref="McpExplorerController"/> requests when
/// <see cref="McpExplorerOptions.Enabled"/> is <c>false</c>.
/// </summary>
internal sealed class McpExplorerEnabledFilter(
    IOptionsMonitor<McpExplorerOptions> options,
    KoanEnvironment environment) : IAsyncResourceFilter
{
    /// <summary>
    /// The one enablement decision for every Explorer door (controller, console renderer): the configured value, else
    /// Development only. A deployed or staged host serves the console, the per-caller map and try-it only when told to.
    /// </summary>
    internal static bool IsEnabled(McpExplorerOptions options, KoanEnvironment environment)
        => options.Enabled ?? KoanEnv.Gate.DevelopmentOnly(environment.Snapshot);

    public Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        if (!IsEnabled(options.CurrentValue, environment))
        {
            context.Result = new NotFoundResult();
            return Task.CompletedTask;
        }

        return next();
    }
}
