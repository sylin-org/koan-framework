using Koan.AI.Connector.OpenAI.Infrastructure;

namespace Koan.AI.Connector.OpenAI.Options;

/// <summary>
/// Configuration of the Codex CLI source (<c>openai-cli</c>), bound from <c>Koan:Ai:OpenAiCli</c>. Its key, when one is
/// configured, is the vendor's: <c>Koan:Ai:OpenAI:ApiKey</c>.
/// </summary>
public sealed class OpenAiCliOptions
{
    /// <summary>Executable name or path of the Codex CLI. Default is <c>codex</c>.</summary>
    public string Executable { get; set; } = Constants.Cli.Executable;

    /// <summary>The model the CLI answers with when a request names none; when null, the CLI's own default.</summary>
    public string? Model { get; set; }

    /// <summary>Source election priority (higher wins). Default is 31.</summary>
    public int Priority { get; set; } = Constants.Cli.Priority;

    /// <summary>How long one CLI run may take, in seconds. Default is 180.</summary>
    public int TimeoutSeconds { get; set; } = Constants.Cli.TimeoutSeconds;

    /// <summary>Whether the CLI, which runs with a developer's local credentials, may run in Production. Default is false.</summary>
    public bool AllowInProduction { get; set; } = Constants.Cli.AllowInProduction;
}
