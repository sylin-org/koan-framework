using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Mcp.CustomTools;
using Koan.Mcp.Execution;
using Koan.Mcp.Options;
using Koan.Web.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Mcp.Resources;

/// <summary>
/// AN8 (docs/assessment/09 §11.1) — the <c>koan://self</c> self-introduction: the projector's per-grant
/// output rendered in TWO faces in one resource. A first-person <c>prose</c> greeting (the menu, written
/// from the app identity + the verbs visible to THIS caller) AND the <c>structured</c> contract beneath it
/// (exact entities/verbs and custom workflow tools). Prose is the greeting; structured is the contract — prose is NEVER the only
/// form (it is lossy; exact verb names/schemas don't survive a friendly sentence). The menu reshapes per
/// grant and is authored by nobody — rename the app → it updates; a walled entity → it vanishes.
///
/// App identity is <c>[KoanApp]</c> → <see cref="KoanEnv.CurrentSnapshot"/>.Application (no
/// <c>[McpApplication]</c>, 09 §13). The Door's "one step further" line + admin-tier semantics layer on
/// with AN5 (the Door projection).
/// </summary>
public sealed class SelfResourceProvider : IMcpResourceProvider
{
    public const string ResourceUri = "koan://self";

    private readonly McpEntityRegistry _registry;
    private readonly McpCustomToolRegistry _customTools;
    private readonly IAccessGateCache _gateCache;
    private readonly IOptions<McpServerOptions> _options;
    private readonly IServiceScopeFactory? _scopes;
    private readonly McpAiWorkRegistry? _aiWorks;

    /// <summary>SEC-0011: verbs are listed by the authorization ladder of a fresh scope from <paramref name="scopes"/>,
    /// the decision the endpoint enforces.</summary>
    public SelfResourceProvider(
        McpEntityRegistry registry,
        McpCustomToolRegistry customTools,
        IAccessGateCache gateCache,
        IOptions<McpServerOptions> options,
        IServiceScopeFactory scopes,
        McpAiWorkRegistry? aiWorks = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _customTools = customTools ?? throw new ArgumentNullException(nameof(customTools));
        _gateCache = gateCache ?? throw new ArgumentNullException(nameof(gateCache));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _scopes = scopes; // null only through the obsolete constructor
        _aiWorks = aiWorks;
    }

    [Obsolete("Lists verbs by the compiled gate alone, which skips agent grants, the default decision and added authorization providers. Pass an IServiceScopeFactory (SEC-0011).")]
    public SelfResourceProvider(
        McpEntityRegistry registry,
        McpCustomToolRegistry customTools,
        IAccessGateCache gateCache,
        IOptions<McpServerOptions> options)
        : this(registry, customTools, gateCache, options, scopes: null!, aiWorks: null)
    {
    }

    public IEnumerable<McpResourceDescriptor> List(ClaimsPrincipal? user)
    {
        yield return new McpResourceDescriptor(
            ResourceUri,
            "About this application",
            "A first-person introduction to what this application is and what you can do here, right now.",
            "application/json");
    }

    public McpResourceContents? Read(string uri, ClaimsPrincipal? user)
    {
        if (!string.Equals(uri, ResourceUri, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var app = KoanEnv.CurrentSnapshot.Application;
        using var visibility = McpVerbVisibility.For(_scopes, _gateCache, user);
        var visible = EntityProjection.Visible(_registry, _gateCache, visibility, user).GetAwaiter().GetResult();
        var visibleCustomTools = CustomToolProjection.Visible(_customTools, _options.Value, visibility).GetAwaiter().GetResult();

        var visibleAiWorkTools = new List<McpAiWorkTool>();
        if (_aiWorks is not null)
        {
            foreach (var workTool in _aiWorks.Tools.Where(static t => t.IsMcpExposed).OrderBy(static t => t.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (visibility.Allows(workTool).GetAwaiter().GetResult())
                {
                    visibleAiWorkTools.Add(workTool);
                }
            }
        }

        var entities = new JsonArray(visible.Select(v => (JsonNode?)new JsonObject
        {
            ["name"] = v.Registration.DisplayName,
            ["description"] = v.Registration.Attribute.Description,
            ["verbs"] = new JsonArray(v.Verbs.Select(tool => (JsonNode?)new JsonObject
            {
                ["name"] = tool.Name,
                ["operation"] = tool.DomainMethod?.Name ?? (tool.TransitionVerb is not null ? $"Transition:{tool.TransitionVerb}" : tool.Operation.ToString()),
                ["isMutation"] = tool.IsMutation
            }).ToArray())
        }).ToArray());

        var customToolNodes = visibleCustomTools.Select(tool => (JsonNode?)new JsonObject
        {
            ["name"] = tool.Name,
            ["description"] = tool.Description,
            ["isMutation"] = tool.IsMutation
        }).Concat(visibleAiWorkTools.Select(tool => (JsonNode?)new JsonObject
        {
            ["name"] = tool.Name,
            ["description"] = tool.Description,
            ["isMutation"] = tool.IsMutation
        })).ToArray();

        var customTools = new JsonArray(customToolNodes);
        var allCustomNames = visibleCustomTools.Select(t => t.Name).Concat(visibleAiWorkTools.Select(t => t.Name)).ToArray();

        var document = new JsonObject
        {
            ["prose"] = BuildProse(app, visible, allCustomNames),
            ["identity"] = new JsonObject
            {
                ["name"] = app.Name,
                ["code"] = app.Code,
                ["description"] = app.Description,
                ["contactEmail"] = app.ContactEmail,
                ["supportUrl"] = app.SupportUrl,
                ["tags"] = new JsonArray(app.Tags.Select(t => (JsonNode?)t).ToArray())
            },
            ["entities"] = entities,
            ["customTools"] = customTools
        };

        return new McpResourceContents(ResourceUri, "application/json", McpJson.ToCompactJson(document));
    }

    private static string BuildProse(
        ApplicationIdentitySnapshot app,
        IReadOnlyList<(McpEntityRegistration Registration, IReadOnlyList<McpToolDefinition> Verbs, IReadOnlyList<EntityProjection.Door> Doors)> visible,
        IReadOnlyList<string> customToolNames)
    {
        var sb = new StringBuilder();
        sb.Append("I'm ").Append(app.Name).Append('.');
        if (!string.IsNullOrWhiteSpace(app.Description))
        {
            sb.Append(' ').Append(app.Description.TrimEnd('.')).Append('.');
        }

        if (visible.Count == 0 && customToolNames.Count == 0)
        {
            sb.Append(" There's nothing here you can use yet.");
            return sb.ToString();
        }

        if (visible.Count > 0)
        {
            sb.Append(" You can work with: ")
              .Append(string.Join(", ", visible.Select(v => v.Registration.DisplayName)))
              .Append('.');
        }

        foreach (var (registration, verbs, _) in visible)
        {
            var canModify = verbs.Any(tool => tool.IsMutation);
            sb.Append(" For ").Append(registration.DisplayName).Append(" you can ")
              .Append(canModify ? "read and modify" : "read")
              .Append(" records.");
        }

        if (customToolNames.Count > 0)
        {
            sb.Append(" You can use application tools: ")
              .Append(string.Join(", ", customToolNames))
              .Append('.');
        }

        return sb.ToString();
    }
}
