using Koan.AI.Connector.Gemini.Infrastructure;

namespace Koan.AI.Connector.Gemini.Options;

/// <summary>
/// Configuration of the Gemini CLI source (<c>gemini-cli</c>), bound from <c>Koan:Ai:GeminiCli</c>. Its key, when one
/// is configured, is the vendor's: <c>Koan:Ai:Gemini:ApiKey</c>.
/// </summary>
public sealed class GeminiCliOptions
{
    /// <summary>Executable name or path of the Gemini CLI. Default is <c>gemini</c>.</summary>
    public string Executable { get; set; } = Constants.Cli.Executable;

    /// <summary>The model the CLI answers with when a request names none; when null, the CLI's own default.</summary>
    public string? Model { get; set; }

    /// <summary>Source election priority (higher wins). Default is 30.</summary>
    public int Priority { get; set; } = Constants.Cli.Priority;

    /// <summary>How long one CLI run may take, in seconds. Default is 180.</summary>
    public int TimeoutSeconds { get; set; } = Constants.Cli.TimeoutSeconds;

    /// <summary>Whether the CLI, which runs with a developer's local credentials, may run in Production. Default is false.</summary>
    public bool AllowInProduction { get; set; } = Constants.Cli.AllowInProduction;

    /// <summary>
    /// Whether a prompt a remote caller wrote (over Koan's HTTP or MCP projection) may go to the CLI, which can read
    /// files and run tools on this host (AI-0050). Default is false, in every environment: the application's own
    /// prompts reach it either way.
    /// </summary>
    public bool AllowCallerPrompts { get; set; }

    /// <summary>
    /// Whether <c>Imagine</c> may run: gemini then approves every action itself (<c>--yolo</c>) (AI-0050). Default is
    /// false; a caller's prompt never reaches it either way.
    /// </summary>
    public bool AllowImagine { get; set; }
}
