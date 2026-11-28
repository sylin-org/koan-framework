using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Koan.Core;
using Koan.Mcp.CustomTools;
using Koan.Mcp.Hosting;
using Koan.Mcp.Options;
using Koan.Web.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Mcp.Resources;

/// <summary>
/// WEB-0072 — the single per-caller surface projection that backs the MCP Explorer console and the
/// <c>{baseRoute}/map.json</c> endpoint. It mirrors exactly what the caller's MCP client sees (the same
/// <see cref="EntityProjection.Visible"/> gate the resources path uses), enriched with each tool's
/// description, input schema, and annotations so a human console can render an invocation form.
/// <para>
/// Three-state honesty (SEC-0004/0005): callable <c>tools</c> appear, denied-but-<c>[Door]</c> verbs are
/// disclosed under <c>doors</c> with their unlock <c>needs</c>, and Walls (role-gated or un-doored denials)
/// leave no trace. The result is <b>anonymous-safe by construction</b> — it discloses nothing the protocol
/// does not already hand that caller. Pass a real anonymous <see cref="ClaimsPrincipal"/> on the web path,
/// never <c>null</c> (null is STDIO local-trust and would suppress the Door disclosure).
/// </para>
/// </summary>
public sealed class McpSurfaceProjector
{
    private readonly McpEntityRegistry _registry;
    private readonly McpCustomToolRegistry _customTools;
    private readonly IAccessGateCache _gateCache;
    private readonly IOptionsMonitor<McpServerOptions> _serverOptions;
    private readonly IServiceScopeFactory? _scopes;
    private readonly McpAiWorkRegistry? _aiWorks;

    /// <summary>SEC-0011: verbs are listed by the authorization ladder of a fresh scope from <paramref name="scopes"/>,
    /// the decision the endpoint enforces.</summary>
    public McpSurfaceProjector(McpEntityRegistry registry, McpCustomToolRegistry customTools, IAccessGateCache gateCache,
        IOptionsMonitor<McpServerOptions> serverOptions, IServiceScopeFactory scopes, McpAiWorkRegistry? aiWorks = null)
    {
        _registry = registry;
        _customTools = customTools;
        _gateCache = gateCache;
        _serverOptions = serverOptions;
        _scopes = scopes; // null only through the obsolete constructor
        _aiWorks = aiWorks;
    }

    [System.Obsolete("Lists verbs by the compiled gate alone, which skips agent grants, the default decision and added authorization providers. Pass an IServiceScopeFactory (SEC-0011).")]
    public McpSurfaceProjector(McpEntityRegistry registry, McpCustomToolRegistry customTools, IAccessGateCache gateCache, IOptionsMonitor<McpServerOptions> serverOptions)
        : this(registry, customTools, gateCache, serverOptions, scopes: null!, aiWorks: null)
    {
    }

    /// <summary>Project the per-caller surface document for <paramref name="user"/>.</summary>
    public JsonObject Project(ClaimsPrincipal? user)
    {
        var app = KoanEnv.CurrentSnapshot.Application;
        var options = _serverOptions.CurrentValue;

        var entities = new JsonArray();
        // SEC-0014: under an exposure mode that does not expose tools the caller's client sees none, so neither does
        // the console.
        var toolsExposed = McpExposure.ExposesTools(McpExposure.Resolve(options));
        using var visibility = Koan.Mcp.Execution.McpVerbVisibility.For(_scopes, _gateCache, user);
        var visible = toolsExposed
            ? EntityProjection.Visible(_registry, _gateCache, visibility, user).GetAwaiter().GetResult()
            : [];
        foreach (var (registration, verbs, doors) in visible)
        {
            var tools = new JsonArray();
            foreach (var verb in verbs)
            {
                tools.Add(ToolJson(McpRpcHandler.ToolDescriptor.From(registration, verb)));
            }

            var entity = new JsonObject
            {
                ["name"] = registration.DisplayName,
                ["description"] = registration.Attribute.Description,
                ["tools"] = tools,
            };

            // SEC-0005 Door: denied-but-disclosed verbs with how to unlock them. Omitted entirely when empty —
            // a Wall leaves no trace (privilege non-enumeration).
            if (doors.Count > 0)
            {
                entity["doors"] = new JsonArray(doors.Select(door => (JsonNode?)new JsonObject
                {
                    ["name"] = door.Tool.Name,
                    ["operation"] = door.Tool.DomainMethod?.Name ?? (door.Tool.TransitionVerb is not null ? $"Transition:{door.Tool.TransitionVerb}" : door.Tool.Operation.ToString()),
                    ["needs"] = door.Needs,
                }).ToArray());
            }

            entities.Add(entity);
        }

        var customTools = new JsonArray();
        foreach (var tool in toolsExposed ? CustomToolProjection.Visible(_customTools, options, visibility).GetAwaiter().GetResult() : [])
        {
            customTools.Add(ToolJson(McpRpcHandler.ToolDescriptor.FromCustom(tool)));
        }

        if (toolsExposed && _aiWorks is not null)
        {
            foreach (var workTool in _aiWorks.Tools.Where(static t => t.IsMcpExposed).OrderBy(static t => t.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (visibility.Allows(workTool).GetAwaiter().GetResult())
                {
                    customTools.Add(ToolJson(McpRpcHandler.ToolDescriptor.FromAiWork(workTool)));
                }
            }
        }

        string? instructions;
        using (var scope = _scopes?.CreateScope())
            instructions = Koan.Mcp.Hosting.McpInstructions.Of(scope?.ServiceProvider, options, default).GetAwaiter().GetResult();

        return new JsonObject
        {
            ["identity"] = new JsonObject
            {
                ["name"] = app.Name,
                ["code"] = app.Code,
                ["description"] = app.Description,
                ["contactEmail"] = app.ContactEmail,
                ["supportUrl"] = app.SupportUrl,
                ["tags"] = new JsonArray(app.Tags.Select(t => (JsonNode?)t).ToArray()),
            },
            // WEB-0072 P2: the LLM-facing guidance the initialize handshake returns — surfaced so the console can
            // show "what the agent is told" (and a developer can tune it).
            ["instructions"] = instructions,
            ["transport"] = new JsonObject
            {
                ["stdio"] = options.EnableStdioTransport,
                ["streamableHttp"] = options.EnableStreamableHttpTransport,
                ["httpRoute"] = string.IsNullOrWhiteSpace(options.HttpRoute) ? "/mcp" : options.HttpRoute.TrimEnd('/'),
            },
            ["entities"] = entities,
            ["customTools"] = customTools,
        };
    }

    // DeepClone the schema/annotation JsonObjects: the registry shares one instance per tool, and a JsonNode may not
    // be parented twice — cloning keeps the registry's structure intact while we compose the document.
    private static JsonObject ToolJson(McpRpcHandler.ToolDescriptor descriptor)
    {
        var o = new JsonObject
        {
            ["name"] = descriptor.Name,
            ["description"] = descriptor.Description,
            ["inputSchema"] = descriptor.InputSchema?.DeepClone(),
            ["annotations"] = descriptor.Annotations?.DeepClone(),
            ["metadata"] = descriptor.Metadata?.DeepClone(),
        };
        if (descriptor.OutputSchema is not null) o["outputSchema"] = descriptor.OutputSchema.DeepClone();
        return o;
    }
}
