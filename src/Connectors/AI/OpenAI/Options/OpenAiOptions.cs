using Koan.AI.Connector.OpenAI.Infrastructure;

namespace Koan.AI.Connector.OpenAI.Options;

/// <summary>
/// Configuration options for the OpenAI and OpenAI-compatible AI connector.
/// Bound from <c>Koan:Ai:OpenAI</c>.
/// </summary>
public sealed class OpenAiOptions
{
    /// <summary>
    /// API key sent as a Bearer token. Falls back to the <c>OPENAI_API_KEY</c> environment variable when empty.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Base URL for the OpenAI or OpenAI-compatible API (e.g., <c>https://api.openai.com</c>,
    /// <c>https://openrouter.ai/api</c>, Groq, Azure OpenAI, or vLLM).
    /// </summary>
    public string BaseUrl { get; set; } = Constants.Defaults.BaseUrl;

    /// <summary>Optional <c>OpenAI-Organization</c> request header.</summary>
    public string? Organization { get; set; }

    /// <summary>Optional <c>OpenAI-Project</c> request header.</summary>
    public string? Project { get; set; }

    /// <summary>Default model used for chat, vision, tools, and structured output.</summary>
    public string DefaultModel { get; set; } = Constants.Defaults.DefaultModel;

    /// <summary>Default model used for embeddings.</summary>
    public string EmbeddingModel { get; set; } = Constants.Defaults.EmbeddingModel;

    /// <summary>Default model used for image generation and editing.</summary>
    public string ImageModel { get; set; } = Constants.Defaults.ImageModel;

    /// <summary>Default model used for audio transcription.</summary>
    public string TranscribeModel { get; set; } = Constants.Defaults.TranscribeModel;

    /// <summary>Default model used for text-to-speech synthesis.</summary>
    public string SpeakModel { get; set; } = Constants.Defaults.SpeakModel;

    /// <summary>Default voice used for text-to-speech synthesis.</summary>
    public string DefaultVoice { get; set; } = Constants.Defaults.DefaultVoice;

    /// <summary>Source election priority for Cloud HTTP (higher wins). Default is 52.</summary>
    public int Priority { get; set; } = Constants.Defaults.Priority;

    /// <summary>Source election priority for Codex CLI transport (higher wins). Default is 31.</summary>
    public int CliPriority { get; set; } = Constants.Defaults.CliPriority;

    /// <summary>Whether to allow the local Codex CLI transport in Production environments. Default is false.</summary>
    public bool AllowCliInProduction { get; set; } = Constants.Defaults.AllowCliInProduction;

    /// <summary>Executable name or path for the Codex CLI. Default is <c>"codex"</c>.</summary>
    public string CliExecutable { get; set; } = Constants.Defaults.CliExecutable;

    /// <summary>Optional model override for the Codex CLI. When null, Codex uses its configured default model.</summary>
    public string? CliModel { get; set; }

    /// <summary>HTTP request timeout in seconds. Default is 120.</summary>
    public int RequestTimeoutSeconds { get; set; } = Constants.Defaults.RequestTimeoutSeconds;

    /// <summary>Codex CLI subprocess timeout in seconds. Default is 180.</summary>
    public int CliTimeoutSeconds { get; set; } = Constants.Defaults.CliTimeoutSeconds;

    /// <summary>A copy of these options that calls <paramref name="baseUrl"/>.</summary>
    internal OpenAiOptions WithBaseUrl(string baseUrl)
    {
        var copy = (OpenAiOptions)MemberwiseClone();
        copy.BaseUrl = baseUrl;
        return copy;
    }
}
