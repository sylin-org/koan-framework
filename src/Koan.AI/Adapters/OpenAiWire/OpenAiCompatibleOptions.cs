using System.ComponentModel;

namespace Koan.AI.Adapters.OpenAiWire;

/// <summary>
/// Shared connection, authentication, model and timeout options for
/// OpenAI-compatible inference connectors.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public class OpenAiCompatibleOptions
{
    public string[] Endpoints { get; set; } = [];
    public string? ApiKey { get; set; }
    public string? DefaultModel { get; set; }
    public int RequestTimeoutSeconds { get; set; } = 120;

    /// <summary>The source's order among usable local sources in election (Ai§7); higher wins.</summary>
    public int Priority { get; set; } = 50;

    /// <summary>How long a call waits for the adapter's node to finish initializing, and the bound on its probe.</summary>
    public TimeSpan ReadyTimeout { get; set; } = TimeSpan.FromSeconds(30);
}
