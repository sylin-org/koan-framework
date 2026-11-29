namespace Koan.AI.Resilience;

/// <summary>
/// What a hosted AI provider's refusal means for the caller, independent of the vendor's own wire vocabulary.
/// </summary>
public enum AiProviderFailureKind
{
    /// <summary>The provider rejected the credentials this application sent (HTTP 401, or a vendor "invalid key" code).</summary>
    Unauthenticated,

    /// <summary>The credentials were understood but the account, key, or quota may not perform the request (HTTP 403, or quota/billing codes).</summary>
    Forbidden,

    /// <summary>The provider is rate limiting this application (HTTP 429, Anthropic <c>rate_limit_error</c>, Gemini <c>RESOURCE_EXHAUSTED</c>).</summary>
    RateLimited,

    /// <summary>The provider is temporarily unable to serve (HTTP 503, Anthropic 529 / <c>overloaded_error</c>, Gemini <c>UNAVAILABLE</c>).</summary>
    Overloaded,

    /// <summary>The provider rejected the request itself as malformed or unsupported (HTTP 400, 409, 413, 415, 422).</summary>
    InvalidRequest,

    /// <summary>The requested model or resource does not exist at the provider (HTTP 404).</summary>
    NotFound,

    /// <summary>Any other provider failure, including 5xx responses other than 503 and unrecognized stream errors.</summary>
    Upstream
}
