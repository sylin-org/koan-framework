using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.AI;
using Koan.AI.Contracts.Models;
using Koan.Mcp.CustomTools;
using Koan.Mcp.Hosting;
using Koan.Mcp.Options;
using Koan.Mcp.Resources;
using Koan.Web.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Mcp.Execution;

internal sealed class McpAiToolProvider : IAiToolProvider
{
    private readonly McpEntityRegistry _registry;
    private readonly McpServer _mcpServer;
    private readonly IAccessGateCache _gateCache;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptionsMonitor<McpServerOptions> _optionsMonitor;
    private readonly McpCustomToolRegistry? _customTools;
    private readonly IHttpContextAccessor? _httpContextAccessor;
    private readonly McpAiWorkRegistry? _aiWorks;
    private readonly McpAiWorkExecutor? _aiWorkExecutor;

    public McpAiToolProvider(
        McpEntityRegistry registry,
        McpServer mcpServer,
        IAccessGateCache gateCache,
        IServiceScopeFactory scopeFactory,
        IOptionsMonitor<McpServerOptions> optionsMonitor,
        McpCustomToolRegistry? customTools = null,
        IHttpContextAccessor? httpContextAccessor = null,
        McpAiWorkRegistry? aiWorks = null,
        McpAiWorkExecutor? aiWorkExecutor = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _mcpServer = mcpServer ?? throw new ArgumentNullException(nameof(mcpServer));
        _gateCache = gateCache ?? throw new ArgumentNullException(nameof(gateCache));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _optionsMonitor = optionsMonitor ?? throw new ArgumentNullException(nameof(optionsMonitor));
        _customTools = customTools;
        _httpContextAccessor = httpContextAccessor;
        _aiWorks = aiWorks;
        _aiWorkExecutor = aiWorkExecutor;
    }

    public async Task<IReadOnlyList<AiToolDefinition>> GetToolsAsync(
        IReadOnlyList<Type>? entityTypes,
        ClaimsPrincipal? principal,
        CancellationToken ct = default)
    {
        var options = _optionsMonitor.CurrentValue;
        var exposure = McpExposure.Resolve(options);
        if (!McpExposure.ExposesTools(exposure))
        {
            return [];
        }

        var effectiveUser = ResolveUser(principal);
        using var visibility = McpVerbVisibility.For(_scopeFactory, _gateCache, effectiveUser);

        var filterSet = entityTypes is { Count: > 0 }
            ? new HashSet<Type>(entityTypes)
            : null;

        var tools = new List<AiToolDefinition>();

        foreach (var registration in _registry.Registrations)
        {
            if (filterSet is not null && !filterSet.Contains(registration.EntityType))
            {
                continue;
            }

            foreach (var tool in registration.Tools)
            {
                if (await visibility.Allows(registration, tool, ct).ConfigureAwait(false))
                {
                    tools.Add(new AiToolDefinition(
                        tool.Name,
                        tool.Description,
                        tool.InputSchema.ToJsonString(McpJson.CompactOptions)));
                }
            }
        }

        if (filterSet is null && _customTools is not null)
        {
            var visibleCustom = await CustomToolProjection.Visible(_customTools, options, visibility, ct).ConfigureAwait(false);
            foreach (var custom in visibleCustom)
            {
                tools.Add(new AiToolDefinition(
                    custom.Name,
                    custom.Description,
                    custom.InputSchema.ToJsonString(McpJson.CompactOptions)));
            }
        }

        if (_aiWorks is not null)
        {
            foreach (var workTool in _aiWorks.Tools)
            {
                if (filterSet is not null)
                {
                    if (!filterSet.Contains(workTool.WorkType))
                    {
                        continue;
                    }
                }
                else if (!workTool.IsMcpExposed)
                {
                    continue;
                }

                if (await visibility.Allows(workTool, ct).ConfigureAwait(false))
                {
                    tools.Add(new AiToolDefinition(
                        workTool.Name,
                        workTool.Description,
                        workTool.InputSchema.ToJsonString(McpJson.CompactOptions)));
                }
            }
        }

        return tools;
    }

    public async Task<string> ExecuteToolAsync(
        string toolName,
        string argumentsJson,
        ClaimsPrincipal? principal,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);

        JsonObject argsObj;
        if (!string.IsNullOrWhiteSpace(argumentsJson))
        {
            try
            {
                argsObj = JsonNode.Parse(argumentsJson) as JsonObject ?? new JsonObject();
            }
            catch (JsonException)
            {
                argsObj = new JsonObject();
            }
        }
        else
        {
            argsObj = new JsonObject();
        }

        var effectiveUser = ResolveUser(principal);

        if (_aiWorks is not null &&
            _aiWorkExecutor is not null &&
            !_registry.TryGetTool(toolName, out _, out _) &&
            (_customTools is null || !_customTools.TryGet(toolName, out _)) &&
            _aiWorks.TryGet(toolName, out var workTool))
        {
            var workResult = await _aiWorkExecutor.Execute(workTool, argsObj, ct, effectiveUser).ConfigureAwait(false);
            if (workResult.Success)
            {
                if (workResult.Payload is JsonValue jv && McpJson.TryGetStrictString(jv, out var str))
                {
                    return str ?? string.Empty;
                }

                return workResult.Payload is null ? string.Empty : McpJson.ToCompactJson(workResult.Payload);
            }

            return workResult.Problem?.ToJsonString(McpJson.CompactOptions)
                ?? JsonSerializer.Serialize(new { error = workResult.ErrorMessage ?? "Tool execution failed" }, McpJson.CompactOptions);
        }

        var handler = _mcpServer.CreateHandler();
        var callResult = await handler.CallToolFor(
            new McpRpcHandler.ToolsCallParams { Name = toolName, Arguments = argsObj },
            effectiveUser,
            ct).ConfigureAwait(false);

        if (callResult.Content is { Count: > 0 })
        {
            return callResult.Content.Count == 1
                ? callResult.Content[0].Text
                : string.Join("\n", callResult.Content.Select(static c => c.Text));
        }

        return callResult.StructuredContent?.ToJsonString(McpJson.CompactOptions)
            ?? (callResult.IsError ? "{\"error\":\"Tool execution failed\"}" : "{}");
    }

    private ClaimsPrincipal ResolveUser(ClaimsPrincipal? principal)
        => principal ?? _httpContextAccessor?.HttpContext?.User ?? new ClaimsPrincipal();
}
