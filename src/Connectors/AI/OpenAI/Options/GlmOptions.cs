using Koan.AI.Connector.OpenAI.Infrastructure;

namespace Koan.AI.Connector.OpenAI.Options;

/// <summary>
/// Configuration for the GLM (Zhipu AI / Z.ai) provider <c>glm</c>, served by this package over the OpenAI
/// chat-completions wire. Bound from <c>Koan:Ai:Glm</c>.
/// </summary>
public sealed class GlmOptions
{
    /// <summary>
    /// API key sent as a Bearer token. Falls back to the <c>GLM_API_KEY</c> environment variable, then to
    /// <c>ZHIPU_API_KEY</c>, when empty. Without a key the provider stays inactive.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Base URL including the <c>/api/paas/v4</c> version segment. Default <c>https://open.bigmodel.cn/api/paas/v4</c>
    /// (mainland); the international endpoint is <c>https://api.z.ai/api/paas/v4</c>.
    /// </summary>
    public string BaseUrl { get; set; } = Constants.Glm.BaseUrl;

    /// <summary>Default chat model. Default <c>glm-5.1</c>.</summary>
    public string DefaultModel { get; set; } = Constants.Glm.DefaultModel;

    /// <summary>Model used for requests that carry image content and name no other model. Default <c>glm-5.3-flash</c>.</summary>
    public string VisionModel { get; set; } = Constants.Glm.VisionModel;

    /// <summary>Default embedding model. Default <c>embedding-3</c> (2048 dimensions).</summary>
    public string EmbeddingModel { get; set; } = Constants.Glm.EmbeddingModel;

    /// <summary>Source election priority (higher wins). Default is 49, below the OpenAI, Anthropic, and Gemini clouds.</summary>
    public int Priority { get; set; } = Constants.Glm.Priority;

    /// <summary>HTTP request timeout in seconds, retry waits included. Default is 120.</summary>
    public int RequestTimeoutSeconds { get; set; } = Constants.Glm.RequestTimeoutSeconds;
}
