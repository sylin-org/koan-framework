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
}
