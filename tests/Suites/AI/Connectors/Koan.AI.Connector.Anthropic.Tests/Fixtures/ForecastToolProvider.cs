using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Json;
using Koan.AI.Contracts.Models;

namespace Koan.AI.Connector.Anthropic.Tests.Fixtures;

/// <summary>The host's <see cref="IAiToolProvider"/>: serves <c>get_forecast</c> and records every invocation.</summary>
public sealed class ForecastToolProvider : IAiToolProvider
{
    private readonly ConcurrentQueue<(string Name, string ArgumentsJson)> _calls = new();

    public IReadOnlyList<(string Name, string ArgumentsJson)> Calls => _calls.ToArray();

    public Task<IReadOnlyList<AiToolDefinition>> GetToolsAsync(
        IReadOnlyList<Type>? entityTypes,
        ClaimsPrincipal? principal,
        CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<AiToolDefinition>>(
            [new AiToolDefinition(ForecastToolset.ToolName, "Get the forecast for one city.", ForecastToolset.ToolSchema)]);

    public Task<string> ExecuteToolAsync(
        string toolName,
        string argumentsJson,
        ClaimsPrincipal? principal,
        CancellationToken ct = default)
    {
        _calls.Enqueue((toolName, argumentsJson));
        using var arguments = JsonDocument.Parse(argumentsJson);
        var city = arguments.RootElement.GetProperty("city").GetString();
        return Task.FromResult(city == "Tokyo" ? "sunny 24C" : "rain 18C");
    }
}
