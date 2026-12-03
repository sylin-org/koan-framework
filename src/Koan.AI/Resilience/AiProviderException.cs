using Koan.Core.Failures;
using System.Net;

namespace Koan.AI.Resilience;

/// <summary>
/// A hosted AI provider refused or failed a request. Derives from <see cref="HttpRequestException"/> so callers that
/// already catch it and read <see cref="HttpRequestException.StatusCode"/> keep working, while
/// <see cref="Kind"/>, <see cref="RetryAfter"/>, and <see cref="Provider"/> give a provider-neutral meaning.
/// </summary>
/// <remarks>
/// <see cref="Exception.Message"/> is corrective: it names the provider, the failure meaning, the HTTP status, and for
/// credential failures the configuration key or environment variable to set. It never contains a credential, a
/// request header value, or the upstream body; <see cref="ProviderErrorCode"/> and <see cref="ProviderMessage"/> are
/// bounded, redacted extracts of the vendor's own error fields. Instances are normally built by
/// <see cref="AiProviderFailure"/>.
/// </remarks>
public sealed class AiProviderException : HttpRequestException
{
    /// <summary>Creates a provider failure with no retry hint and no vendor detail.</summary>
    /// <param name="provider">The provider id (for example <c>openai</c>, <c>anthropic</c>, <c>gemini</c>, <c>glm</c>).</param>
    /// <param name="kind">The provider-neutral meaning of the failure.</param>
    /// <param name="statusCode">The upstream HTTP status, or null when none applies.</param>
    /// <param name="message">The corrective message. The caller is responsible for keeping credentials out of it.</param>
    public AiProviderException(
        string provider,
        AdapterFailureKind kind,
        HttpStatusCode? statusCode,
        string message)
        : this(provider, kind, statusCode, message, retryAfter: null, providerErrorCode: null, providerMessage: null, attempts: 1)
    {
    }

    /// <summary>Creates a provider failure with every observed detail.</summary>
    /// <param name="provider">The provider id (for example <c>openai</c>, <c>anthropic</c>, <c>gemini</c>, <c>glm</c>).</param>
    /// <param name="kind">The provider-neutral meaning of the failure.</param>
    /// <param name="statusCode">The upstream HTTP status, or null when none applies.</param>
    /// <param name="message">The corrective message. The caller is responsible for keeping credentials out of it.</param>
    /// <param name="retryAfter">How long the provider asked the caller to wait, when it said.</param>
    /// <param name="providerErrorCode">The vendor error code or type, when one was present. Key-shaped tokens are
    /// redacted and the text is bounded here, whether or not the producer already did so.</param>
    /// <param name="providerMessage">The vendor error message, when one was present. Key-shaped tokens are redacted
    /// and the text is bounded here, whether or not the producer already did so.</param>
    /// <param name="attempts">How many times the request was sent, including retries (at least 1).</param>
    public AiProviderException(
        string provider,
        AdapterFailureKind kind,
        HttpStatusCode? statusCode,
        string message,
        TimeSpan? retryAfter,
        string? providerErrorCode,
        string? providerMessage,
        int attempts)
        : base(message, null, statusCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        Provider = provider;
        Kind = kind;
        RetryAfter = retryAfter is { } delay && delay < TimeSpan.Zero ? TimeSpan.Zero : retryAfter;
        // The constructor is public, so a producer can hand in vendor text it never scrubbed. Redacting here (pattern
        // redaction is idempotent over text AiProviderFailure already scrubbed) keeps every consumer - logs, facts,
        // and the Development Problem at the web boundary - free of key-shaped values without a second redactor.
        ProviderErrorCode = AiSecretRedactor.Redact(providerErrorCode, [], AiResilienceConstants.Limits.MaxProviderTextLength);
        ProviderMessage = AiSecretRedactor.Redact(providerMessage, [], AiResilienceConstants.Limits.MaxProviderTextLength);
        Attempts = attempts < 1 ? 1 : attempts;
    }

    /// <summary>The provider id that failed (for example <c>openai</c>).</summary>
    public string Provider { get; }

    /// <summary>The provider-neutral meaning of the failure.</summary>
    public AdapterFailureKind Kind { get; }

    /// <summary>How long the provider asked the caller to wait before trying again, when it said so.</summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>The vendor's error code or type (for example <c>invalid_api_key</c>, <c>overloaded_error</c>,
    /// <c>RESOURCE_EXHAUSTED</c>), bounded and redacted; null when the body carried none.</summary>
    public string? ProviderErrorCode { get; }

    /// <summary>The vendor's error message, bounded and redacted; null when the body carried none.</summary>
    public string? ProviderMessage { get; }

    /// <summary>How many times the request was sent before this failure surfaced, including transient retries.</summary>
    public int Attempts { get; }

    /// <summary>Whether waiting and trying again could succeed: <see cref="AdapterFailureKind.RateLimited"/> or
    /// <see cref="AdapterFailureKind.Overloaded"/>.</summary>
    public bool IsTransient => Kind is AdapterFailureKind.RateLimited or AdapterFailureKind.Overloaded;
}
