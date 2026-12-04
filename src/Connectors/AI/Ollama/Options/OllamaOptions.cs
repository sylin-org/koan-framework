using Koan.AI.Connector.Ollama.Infrastructure;

namespace Koan.AI.Connector.Ollama.Options;

/// <summary>
/// Configuration options for Ollama adapter.
/// </summary>
public sealed class OllamaOptions
{
    /// <summary>
    /// Exact Ollama endpoints. When empty, Koan discovers one conventional local/container endpoint.
    /// </summary>
    public string[] Endpoints { get; set; } = [];

    /// <summary>
    /// Default model to use for chat and embeddings. A server that does not list it gets it pulled at the source's
    /// provision step, where this host may provision.
    /// </summary>
    public string DefaultModel { get; set; } = Constants.Defaults.Model;

    /// <summary>Election rank among local sources: higher wins.</summary>
    public int Priority { get; set; } = Constants.Defaults.Priority;

    /// <summary>Optional capabilities passed to layered discovery (for example model names).</summary>
    public string[] RequiredCapabilities { get; set; } = [];

    /// <summary>
    /// Maximum number of concurrent requests allowed against a single Ollama endpoint.
    /// Set to 0 to disable throttling. Default is 3.
    /// </summary>
    public int MaxConcurrentRequests { get; set; } = Constants.Defaults.MaxConcurrentRequests;

    /// <summary>The longest one call may take, retry waits included, in seconds. Default 300: a local model may load
    /// before it answers.</summary>
    public int RequestTimeoutSeconds { get; set; } = Constants.Defaults.RequestTimeoutSeconds;
}
