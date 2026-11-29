namespace Koan.AI.Connector.Gemini.Tests.Support;

/// <summary>An agent with unfiltered tools, so <c>AiAgentRunner</c> asks the host's <see cref="IAiToolProvider"/>.</summary>
/// <remarks>The attribute classes are named in full: inside <c>Koan.AI.*</c> the bare name <c>Prompt</c> is also the
/// <c>Koan.AI.Prompt</c> namespace.</remarks>
[PromptAttribute(Instruction)]
[ToolsAttribute]
public sealed class GeminiWeatherAgent : AiAgent
{
    public const string Instruction = "You are a weather assistant. Use the tools.";
}
