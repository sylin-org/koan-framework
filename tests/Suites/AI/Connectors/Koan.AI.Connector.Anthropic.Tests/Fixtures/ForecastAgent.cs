namespace Koan.AI.Connector.Anthropic.Tests.Fixtures;

/// <summary>A tool-using agent driven through the real <c>AiAgentRunner</c> loop against the wire server.</summary>
// Spelled PromptAttribute: inside the Koan.AI namespace tree a bare "Prompt" also names the Koan.AI.Prompt namespace.
[PromptAttribute(ForecastAgent.SystemPrompt)]
[Tools<ForecastToolset>]
public sealed class ForecastAgent : AiAgent
{
    /// <summary>The agent's system prompt (below the 1024-character prompt-cache threshold).</summary>
    public const string SystemPrompt = "You answer weather questions by calling get_forecast for every city named.";
}
