using System.Collections.Immutable;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json.Nodes;
using Koan.AI;
using Koan.Core.Hosting.Bootstrap;
using Koan.Data.Abstractions;
using Koan.Web.Authorization;
using Microsoft.Extensions.Logging;

namespace Koan.Mcp.CustomTools;

public enum McpAiWorkKind
{
    Playbook,
    Agent,
    Judge
}

public sealed class McpAiWorkTool
{
    public required Type WorkType { get; init; }
    public required McpAiWorkKind Kind { get; init; }
    public required Type InputType { get; init; }
    public required Type OutputType { get; init; }
    public Type? InputEntityKeyType { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }
    public required JsonObject InputSchema { get; init; }
    public bool IsMcpExposed { get; init; }
    public bool IsMutation { get; init; }
    public required string GateAction { get; init; }
    public bool IsGenericJudge { get; init; }
    public bool UsesWrappedDtoInput { get; init; }
}

/// <summary>
/// Discovers <see cref="AiPlaybook{TIn, TOut}"/>, <see cref="AiAgent"/>, and <see cref="AiJudge"/> types across loaded
/// assemblies so they can be projected into <c>[Tools&lt;...&gt;]</c> agent toolsets and (when decorated with
/// <c>[Mcp("...")]</c>) onto the MCP <c>tools/list</c> and <c>tools/call</c> surface.
/// </summary>
public sealed class McpAiWorkRegistry
{
    private readonly ILogger<McpAiWorkRegistry> _logger;
    private readonly object _sync = new();
    private IReadOnlyList<McpAiWorkTool>? _tools;
    private IReadOnlyDictionary<string, McpAiWorkTool>? _byName;
    private IReadOnlyDictionary<string, McpAiWorkTool>? _mcpByName;
    private IReadOnlyDictionary<Type, McpAiWorkTool>? _byType;

    public McpAiWorkRegistry(ILogger<McpAiWorkRegistry> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public IReadOnlyList<McpAiWorkTool> Tools
    {
        get { EnsureBuilt(); return _tools!; }
    }

    public bool TryGet(string name, out McpAiWorkTool tool)
    {
        EnsureBuilt();
        if (!string.IsNullOrWhiteSpace(name) && _byName!.TryGetValue(name, out var found))
        {
            tool = found;
            return true;
        }

        tool = null!;
        return false;
    }

    public bool TryGetMcpExposed(string name, out McpAiWorkTool tool)
    {
        EnsureBuilt();
        if (!string.IsNullOrWhiteSpace(name) && _mcpByName!.TryGetValue(name, out var found))
        {
            tool = found;
            return true;
        }

        tool = null!;
        return false;
    }

    public bool TryGetByType(Type workType, out McpAiWorkTool tool)
    {
        ArgumentNullException.ThrowIfNull(workType);
        EnsureBuilt();
        if (_byType!.TryGetValue(workType, out var found))
        {
            tool = found;
            return true;
        }

        tool = null!;
        return false;
    }

    private void EnsureBuilt()
    {
        if (_tools is not null) return;
        lock (_sync)
        {
            if (_tools is not null) return;

            var tools = Discover();
            var byName = new Dictionary<string, McpAiWorkTool>(StringComparer.OrdinalIgnoreCase);
            var mcpByName = new Dictionary<string, McpAiWorkTool>(StringComparer.OrdinalIgnoreCase);
            var byType = new Dictionary<Type, McpAiWorkTool>();

            foreach (var tool in tools)
            {
                byType.TryAdd(tool.WorkType, tool);
                if (tool.IsMcpExposed)
                {
                    mcpByName.TryAdd(tool.Name, tool);
                    byName[tool.Name] = tool;
                }
                else
                {
                    byName.TryAdd(tool.Name, tool);
                }
            }

            _tools = tools;
            _byName = byName;
            _mcpByName = mcpByName;
            _byType = byType;
        }
    }

    private List<McpAiWorkTool> Discover()
    {
        var result = new List<McpAiWorkTool>();

        foreach (var assembly in AssemblyCache.Instance.GetAllAssemblies())
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(static t => t is not null).Cast<Type>().ToArray();
            }

            foreach (var type in types)
            {
                if (type is null || !type.IsClass || type.IsAbstract) continue;
                if (type.IsGenericTypeDefinition || type.ContainsGenericParameters) continue;

                var built = TryBuild(type);
                if (built is not null)
                {
                    result.Add(built);
                }
            }
        }

        _logger.LogDebug("Discovered {Count} AI work MCP tool candidate(s).", result.Count);
        return result;
    }

    private McpAiWorkTool? TryBuild(Type type)
    {
        McpAiWorkKind kind;
        Type inputType;
        Type outputType;
        bool isGenericJudge = false;

        if (FindGenericBase(type, typeof(AiPlaybook<,>)) is { } playbookBase)
        {
            kind = McpAiWorkKind.Playbook;
            var args = playbookBase.GetGenericArguments();
            inputType = args[0];
            outputType = args[1];
        }
        else if (typeof(AiAgent).IsAssignableFrom(type))
        {
            kind = McpAiWorkKind.Agent;
            inputType = typeof(string);
            outputType = typeof(string);
        }
        else if (FindGenericBase(type, typeof(AiJudge<>)) is { } genericJudgeBase)
        {
            kind = McpAiWorkKind.Judge;
            inputType = genericJudgeBase.GetGenericArguments()[0];
            outputType = typeof(JudgeVerdict);
            isGenericJudge = true;
        }
        else if (typeof(AiJudge).IsAssignableFrom(type))
        {
            kind = McpAiWorkKind.Judge;
            inputType = typeof((string Candidate, string? Reference));
            outputType = typeof(JudgeVerdict);
        }
        else
        {
            return null;
        }

        var mcpAttr = type.GetCustomAttribute<McpAttribute>(inherit: true)
            ?? type.GetCustomAttribute<McpEntityAttribute>(inherit: false);
        var isMcpExposed = mcpAttr is not null && mcpAttr.ExposureMode != McpExposureMode.None;

        var name = ResolveToolName(type, mcpAttr);
        var description = ResolveDescription(type, kind, mcpAttr);
        var entityKeyType = typeof(IEntity).IsAssignableFrom(inputType) ? ResolveEntityKeyType(inputType) : null;
        var (schema, usesWrappedDtoInput) = BuildInputSchema(kind, inputType, entityKeyType, isGenericJudge);

        var accessAttr = type.GetCustomAttribute<AccessAttribute>(inherit: true);
        var isReadOnly = type.IsDefined(typeof(McpReadOnlyAttribute), inherit: true) || kind == McpAiWorkKind.Judge;
        var isMutation = type.IsDefined(typeof(McpDestructiveAttribute), inherit: true)
            || (accessAttr is not null && (accessAttr.Write is not null || accessAttr.All is not null));

        var gateAction = ResolveGateAction(isReadOnly, accessAttr);

        return new McpAiWorkTool
        {
            WorkType = type,
            Kind = kind,
            InputType = inputType,
            OutputType = outputType,
            InputEntityKeyType = entityKeyType,
            Name = name,
            Description = description,
            InputSchema = schema,
            IsMcpExposed = isMcpExposed,
            IsMutation = isMutation,
            GateAction = gateAction,
            IsGenericJudge = isGenericJudge,
            UsesWrappedDtoInput = usesWrappedDtoInput
        };
    }

    private static string ResolveToolName(Type type, McpEntityAttribute? mcpAttr)
    {
        if (!string.IsNullOrWhiteSpace(mcpAttr?.Name))
        {
            var trimmed = mcpAttr.Name.Trim();
            return ToolName.IsGood(trimmed) ? trimmed : ToolName.Of(trimmed);
        }

        return ToolName.Of(type.Name);
    }

    private static string ResolveDescription(Type type, McpAiWorkKind kind, McpEntityAttribute? mcpAttr)
    {
        if (!string.IsNullOrWhiteSpace(mcpAttr?.Description))
            return mcpAttr.Description.Trim();

        if (type.GetCustomAttribute<McpDescriptionAttribute>(inherit: true) is { Description.Length: > 0 } mcpDesc)
            return mcpDesc.Description.Trim();

        if (type.GetCustomAttribute<DescriptionAttribute>(inherit: true) is { Description.Length: > 0 } desc)
            return desc.Description.Trim();

        if (type.GetCustomAttribute<PromptAttribute>(inherit: true) is { Template.Length: > 0 } prompt)
            return prompt.Template.Trim();

        return kind switch
        {
            McpAiWorkKind.Playbook => $"Execute {type.Name} playbook.",
            McpAiWorkKind.Agent => $"Ask {type.Name} agent.",
            _ => $"Evaluate with {type.Name}."
        };
    }

    private static (JsonObject Schema, bool UsesWrappedDtoInput) BuildInputSchema(
        McpAiWorkKind kind,
        Type inputType,
        Type? entityKeyType,
        bool isGenericJudge)
    {
        if (entityKeyType is not null)
        {
            return (new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["id"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Identifier of the target entity."
                    }
                },
                ["required"] = new JsonArray("id")
            }, false);
        }

        if (kind == McpAiWorkKind.Agent || inputType == typeof(string))
        {
            return (new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["prompt"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Input prompt or request."
                    }
                },
                ["required"] = new JsonArray("prompt")
            }, false);
        }

        if (kind == McpAiWorkKind.Judge && !isGenericJudge)
        {
            return (new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["candidate"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Candidate output to evaluate."
                    },
                    ["reference"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Optional reference text to evaluate against."
                    }
                },
                ["required"] = new JsonArray("candidate")
            }, false);
        }

        try
        {
            var aiSchema = AiShape.For(inputType).Schema;
            if (JsonNode.Parse(aiSchema.GetRawText()) is JsonObject obj)
            {
                if (string.Equals(obj["type"]?.ToString(), "object", StringComparison.OrdinalIgnoreCase))
                {
                    obj["properties"] ??= new JsonObject();
                    return (obj, false);
                }

                return (new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["input"] = obj
                    },
                    ["required"] = new JsonArray("input")
                }, true);
            }
        }
        catch
        {
            // Fall back to generic object schema if AiShape fails for an unusual input type.
        }

        return (new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject()
        }, false);
    }

    private static string ResolveGateAction(bool isReadOnly, AccessAttribute? access)
    {
        if (isReadOnly) return EntityAuthorizeActions.Read;
        if (access is not null)
        {
            if (access.Write is not null || access.All is not null) return EntityAuthorizeActions.Write;
            if (access.Remove is not null) return EntityAuthorizeActions.Remove;
            if (access.Read is not null) return EntityAuthorizeActions.Read;
        }

        return EntityAuthorizeActions.Read;
    }

    private static Type? FindGenericBase(Type type, Type openGenericBase)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType && current.GetGenericTypeDefinition() == openGenericBase)
            {
                return current;
            }
        }

        return null;
    }

    private static Type? ResolveEntityKeyType(Type entityType)
    {
        return entityType
            .GetInterfaces()
            .FirstOrDefault(static i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEntity<>))?
            .GetGenericArguments()
            .FirstOrDefault();
    }
}
