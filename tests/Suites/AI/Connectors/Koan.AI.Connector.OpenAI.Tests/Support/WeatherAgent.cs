namespace Koan.AI.Connector.OpenAI.Tests.Support;

/// <summary>An agent with unfiltered tools, so the real agent runner asks the host's <see cref="IAiToolProvider"/>
/// for its tools and runs the multi-turn tool loop.</summary>
[Tools]
public sealed class WeatherAgent : AiAgent;
