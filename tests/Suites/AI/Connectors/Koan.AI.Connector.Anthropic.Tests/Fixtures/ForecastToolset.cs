namespace Koan.AI.Connector.Anthropic.Tests.Fixtures;

/// <summary>
/// The tool scope named by <see cref="ForecastAgent"/>'s <c>[Tools]</c>. It is deliberately not an Entity, so no
/// MCP exposure is required; <see cref="ForecastToolProvider"/> serves its single tool.
/// </summary>
public sealed class ForecastToolset
{
    public const string ToolName = "get_forecast";
    public const string ToolSchema = """{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}""";
}
