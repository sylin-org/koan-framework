using Koan.AI.Connector.Gemini.Infrastructure;

namespace Koan.AI.Connector.Gemini.Options;

/// <summary>
/// Configuration of the Antigravity CLI source (<c>agy</c>), bound from <c>Koan:Ai:Agy</c>. Its key, when one is
/// configured, is the vendor's: <c>Koan:Ai:Gemini:ApiKey</c>.
/// </summary>
public sealed class AgyOptions
{
    /// <summary>Executable name or path of the Antigravity CLI. Default is <c>agy</c>.</summary>
    public string Executable { get; set; } = Constants.Agy.Executable;

    /// <summary>The model the CLI answers with when a request names none; when null, the CLI's own default.</summary>
    public string? Model { get; set; }

    /// <summary>Source election priority (higher wins). Default is 29, just under the Gemini CLI.</summary>
    public int Priority { get; set; } = Constants.Agy.Priority;

    /// <summary>How long one CLI run may take, in seconds. Default is 180.</summary>
    public int TimeoutSeconds { get; set; } = Constants.Agy.TimeoutSeconds;

    /// <summary>Whether the CLI, which runs with a developer's local credentials, may run in Production. Default is false.</summary>
    public bool AllowInProduction { get; set; } = Constants.Agy.AllowInProduction;

    /// <summary>
    /// Whether a prompt a remote caller wrote (over Koan's HTTP or MCP projection) may go to the CLI, which can read
    /// files and run tools on this host (AI-0050). Default is false, in every environment: the application's own
    /// prompts reach it either way.
    /// </summary>
    public bool AllowCallerPrompts { get; set; }

    /// <summary>
    /// Whether <c>Imagine</c> may run: agy then skips its permission prompts (<c>--dangerously-skip-permissions</c>)
    /// (AI-0050). Default is false; a caller's prompt never reaches it either way.
    /// </summary>
    public bool AllowImagine { get; set; }
}
