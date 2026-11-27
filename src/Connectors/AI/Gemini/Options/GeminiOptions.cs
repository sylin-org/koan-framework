using Koan.AI.Connector.Gemini.Infrastructure;

namespace Koan.AI.Connector.Gemini.Options;

/// <summary>
/// Configuration options for the Google Gemini AI connector, bound at <c>Koan:Ai:Gemini</c>.
/// </summary>
public sealed class GeminiOptions
{
    /// <summary>
    /// Google Gemini API key. When omitted, falls back to <c>GEMINI_API_KEY</c> or <c>GOOGLE_API_KEY</c>.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Base URL for the Gemini REST API. Defaults to <c>https://generativelanguage.googleapis.com</c>.
    /// </summary>
    public string BaseUrl { get; set; } = Constants.Defaults.BaseUrl;

    /// <summary>
    /// Default model for chat, streaming, vision, audio, PDF, tools, and structured output.
    /// </summary>
    public string DefaultModel { get; set; } = Constants.Defaults.DefaultModel;

    /// <summary>
    /// Default model for text embeddings.
    /// </summary>
    public string EmbeddingModel { get; set; } = Constants.Defaults.EmbeddingModel;

    /// <summary>
    /// Default model for image generation and editing (Nano Banana).
    /// </summary>
    public string ImageModel { get; set; } = Constants.Defaults.ImageModel;

    /// <summary>
    /// Source election priority (higher wins). Defaults to 50.
    /// </summary>
    public int Priority { get; set; } = Constants.Defaults.Priority;

    /// <summary>
    /// HTTP request timeout in seconds. Defaults to 120.
    /// </summary>
    public int RequestTimeoutSeconds { get; set; } = Constants.Defaults.RequestTimeoutSeconds;

    internal string? ResolveApiKey()
    {
        if (!string.IsNullOrWhiteSpace(ApiKey))
        {
            return ApiKey.Trim();
        }

        var envKey = Environment.GetEnvironmentVariable(Constants.EnvVars.GeminiApiKey)
                     ?? Environment.GetEnvironmentVariable(Constants.EnvVars.GoogleApiKey);
        return string.IsNullOrWhiteSpace(envKey) ? null : envKey.Trim();
    }
}
