using Koan.Core;
using Koan.Core.Failures;
using System.Net;

namespace Koan.AI.Resilience;

/// <summary>
/// A hosted AI provider refused or failed a request: AI's family type over <see cref="AdapterFailureException"/>, so
/// <see cref="AdapterFailureException.Kind"/>, <see cref="AdapterFailureException.RetryAfter"/> and
/// <see cref="AdapterFailureException.RetrySafe"/> mean what they mean in every family, while <see cref="Provider"/>,
/// <see cref="StatusCode"/> and the vendor's own code and message add what only AI states.
/// </summary>
/// <remarks>
/// <see cref="Exception.Message"/> is corrective: it names the provider, the failure meaning, the HTTP status, and for
/// credential failures the configuration key or environment variable to set. It never contains a credential, a
/// request header value, or the upstream body; <see cref="ProviderErrorCode"/> and <see cref="ProviderMessage"/> are
/// bounded, redacted extracts of the vendor's own error fields. Instances are normally built by
/// <see cref="AiProviderFailure"/>.
/// </remarks>
public sealed class AiProviderException : AdapterFailureException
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
        : base(
            kind,
            Redactor.Redact(providerErrorCode, [], AiResilienceConstants.Limits.MaxProviderTextLength),
            // Every AI inference call is declared RetryScope.Safe, so a transient kind is also safe to retry.
            retrySafe: kind.IsTransient(),
            message,
            retryAfter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        Provider = provider;
        StatusCode = statusCode;
        // The constructor is public, so a producer can hand in vendor text it never scrubbed. Redacting here (pattern
        // redaction is idempotent over text AiProviderFailure already scrubbed) keeps every consumer - logs, facts,
        // and the Development Problem at the web boundary - free of key-shaped values without a second redactor.
        ProviderErrorCode = NativeCode;
        ProviderMessage = Redactor.Redact(providerMessage, [], AiResilienceConstants.Limits.MaxProviderTextLength);
        Attempts = attempts < 1 ? 1 : attempts;
    }

    /// <summary>The provider id that failed (for example <c>openai</c>).</summary>
    public string Provider { get; }

    /// <summary>The upstream HTTP status, or null when none applies (a stream error event, a connection failure, the
    /// timeout).</summary>
    public HttpStatusCode? StatusCode { get; }

    /// <summary>The vendor's error code or type (for example <c>invalid_api_key</c>, <c>overloaded_error</c>,
    /// <c>RESOURCE_EXHAUSTED</c>), bounded and redacted; null when the body carried none.</summary>
    public string? ProviderErrorCode { get; }

    /// <summary>The vendor's error message, bounded and redacted; null when the body carried none.</summary>
    public string? ProviderMessage { get; }

    /// <summary>How many times the request was sent before this failure surfaced, including transient retries.</summary>
    public int Attempts { get; }

    /// <summary>Whether waiting and trying again could succeed (<see cref="AdapterFailureKinds.IsTransient"/>).</summary>
    public bool IsTransient => Kind.IsTransient();
}
