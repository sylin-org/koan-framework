using System.Collections.Concurrent;
using System.Security.Claims;
using Koan.AI.Contracts.Models;

namespace Koan.AI.Connector.Gemini.Tests.Support;

/// <summary>The host's <see cref="IAiToolProvider"/> for the agent cell: one <c>get_weather</c> tool that records each call.</summary>
internal sealed class WeatherToolProvider : IAiToolProvider
{
    public const string ToolName = "get_weather";
    public const string ToolResult = """{"city":"Lisbon","tempC":21}""";

    private const string Schema = """
        {
          "type": "object",
          "properties": { "city": { "type": "string", "description": "City name" } },
          "required": [ "city" ]
        }
        """;

    private readonly ConcurrentQueue<(string Name, string ArgumentsJson)> _calls = new();

    public IReadOnlyList<(string Name, string ArgumentsJson)> Calls => _calls.ToArray();

    public Task<IReadOnlyList<AiToolDefinition>> GetToolsAsync(
        IReadOnlyList<Type>? entityTypes,
        ClaimsPrincipal? principal,
        CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<AiToolDefinition>>([new AiToolDefinition(ToolName, "Current weather for a city", Schema)]);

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
