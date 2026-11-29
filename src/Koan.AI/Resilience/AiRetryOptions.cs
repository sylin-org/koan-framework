using System.ComponentModel.DataAnnotations;
using Koan.AI.Infrastructure;

namespace Koan.AI.Resilience;

/// <summary>
/// Bounded transient-retry policy for hosted AI provider HTTP calls, bound from <c>Koan:Ai:Retry</c> and applied by
/// <see cref="AiTransientRetryHandler"/>. Only HTTP 429, 503, and Anthropic's 529 are retried.
/// </summary>
public sealed class AiRetryOptions
{
    /// <summary>The configuration section these options bind from: <c>Koan:Ai:Retry</c>.</summary>
    public const string SectionPath = ConfigurationConstants.Retry.Section;

    /// <summary>Whether transient failures are retried at all (<c>Koan:Ai:Retry:Enabled</c>, default true). When false
    /// every response is returned after its first send.</summary>
    public bool Enabled { get; set; } = AiResilienceConstants.Defaults.Enabled;

    /// <summary>Total sends per request including the first (<c>Koan:Ai:Retry:MaxAttempts</c>, default 3, 1 to 10).
    /// 3 means one send plus at most two retries.</summary>
    [Range(AiResilienceConstants.Limits.MinAttempts, AiResilienceConstants.Limits.MaxAttempts)]
    public int MaxAttempts { get; set; } = AiResilienceConstants.Defaults.MaxAttempts;

    /// <summary>The longest single wait before a retry, in seconds (<c>Koan:Ai:Retry:MaxDelaySeconds</c>, default 30,
    /// 0 to 300). A longer <c>Retry-After</c> is capped to this value.</summary>
    [Range(AiResilienceConstants.Limits.MinDelaySeconds, AiResilienceConstants.Limits.MaxDelaySeconds)]
    public int MaxDelaySeconds { get; set; } = AiResilienceConstants.Defaults.MaxDelaySeconds;

    /// <summary>The first backoff wait, in milliseconds, used when the provider sends no <c>Retry-After</c>
    /// (<c>Koan:Ai:Retry:BaseDelayMilliseconds</c>, default 1000, 0 to 60000). It doubles per retry and is capped by
    /// <see cref="MaxDelaySeconds"/>.</summary>
    [Range(AiResilienceConstants.Limits.MinBaseDelayMilliseconds, AiResilienceConstants.Limits.MaxBaseDelayMilliseconds)]
    public int BaseDelayMilliseconds { get; set; } = AiResilienceConstants.Defaults.BaseDelayMilliseconds;
}
