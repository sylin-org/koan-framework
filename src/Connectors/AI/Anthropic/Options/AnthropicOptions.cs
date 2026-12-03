using Koan.AI.Connector.Anthropic.Infrastructure;

namespace Koan.AI.Connector.Anthropic.Options;

/// <summary>
/// Configuration options for the Anthropic Claude AI connector.
/// Bound from <c>Koan:Ai:Anthropic</c>.
/// </summary>
public sealed class AnthropicOptions
{
    /// <summary>
    /// API key sent via the <c>x-api-key</c> header. Falls back to the <c>ANTHROPIC_API_KEY</c>
    /// environment variable when empty.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>Base URL for the Anthropic Messages API.</summary>
    public string BaseUrl { get; set; } = Constants.Defaults.BaseUrl;

    /// <summary>Value for the required <c>anthropic-version</c> header.</summary>
    public string AnthropicVersion { get; set; } = Constants.Defaults.AnthropicVersion;

    /// <summary>Default Claude model used when a request does not specify one.</summary>
    public string DefaultModel { get; set; } = Constants.Defaults.DefaultModel;

    /// <summary>Default <c>max_tokens</c> sent when <c>MaxOutputTokens</c> is omitted.</summary>
    public int DefaultMaxTokens { get; set; } = Constants.Defaults.DefaultMaxTokens;

    /// <summary>
    /// When true, attaches <c>cache_control: { type: "ephemeral" }</c> to system prompt blocks
    /// of at least 1024 characters.
    /// </summary>
    public bool EnablePromptCaching { get; set; } = Constants.Defaults.EnablePromptCaching;

    /// <summary>Source election priority for Cloud HTTP (higher wins). Default is 51.</summary>
    public int Priority { get; set; } = Constants.Defaults.Priority;

    /// <summary>HTTP request timeout in seconds. Default is 120.</summary>
    public int RequestTimeoutSeconds { get; set; } = Constants.Defaults.RequestTimeoutSeconds;

    /// <summary>A copy of these options that calls <paramref name="baseUrl"/>.</summary>
    internal AnthropicOptions WithBaseUrl(string baseUrl)
    {
        var copy = (AnthropicOptions)MemberwiseClone();
        copy.BaseUrl = baseUrl;
        return copy;
    }
}
