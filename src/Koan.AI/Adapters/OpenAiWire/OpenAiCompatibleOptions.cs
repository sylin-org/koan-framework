using System.ComponentModel;
using Koan.Core.Adapters;

namespace Koan.AI.Adapters.OpenAiWire;

/// <summary>
/// Shared connection, authentication, model, timeout, and readiness options for
/// OpenAI-compatible inference connectors.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public class OpenAiCompatibleOptions
{
    public string[] Endpoints { get; set; } = [];
    public string? ApiKey { get; set; }
    public string? DefaultModel { get; set; }
    public int RequestTimeoutSeconds { get; set; } = 120;
    public IAdapterReadinessConfiguration Readiness { get; set; } = new AdapterReadinessConfiguration();
}
