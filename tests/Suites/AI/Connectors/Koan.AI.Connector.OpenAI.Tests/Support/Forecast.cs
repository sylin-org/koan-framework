namespace Koan.AI.Connector.OpenAI.Tests.Support;

/// <summary>The typed result of the structured-output cells.</summary>
public sealed record Forecast(string City, int TemperatureC);
