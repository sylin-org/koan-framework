using System.Collections.Concurrent;
using System.Security.Claims;
using Koan.AI.Contracts.Models;

namespace Koan.AI.Connector.OpenAI.Tests.Support;

/// <summary>A tool provider that offers one function and records every invocation the agent runner makes.</summary>
public sealed class RecordingToolProvider : IAiToolProvider
{
    public const string ToolName = "get_weather";
    public const string ToolResult = """{"city":"Lisbon","temperatureC":21}""";

    private const string ParametersSchema =
        """{"type":"object","properties":{"city":{"type":"string","description":"City name"}},"required":["city"],"additionalProperties":false}""";

    private readonly ConcurrentQueue<(string Name, string ArgumentsJson)> _calls = new();

    /// <summary>Every tool execution, in order.</summary>
    public IReadOnlyList<(string Name, string ArgumentsJson)> Calls => _calls.ToArray();

    public Task<IReadOnlyList<AiToolDefinition>> GetToolsAsync(
        IReadOnlyList<Type>? entityTypes,
        ClaimsPrincipal? principal,
        CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<AiToolDefinition>>(
            [new AiToolDefinition(ToolName, "Current weather for a city.", ParametersSchema)]);

    public Task<string> ExecuteToolAsync(
        string toolName,
        string argumentsJson,
        ClaimsPrincipal? principal,
        CancellationToken ct = default)
    {
        _calls.Enqueue((toolName, argumentsJson));
        return Task.FromResult(ToolResult);
    }
}
