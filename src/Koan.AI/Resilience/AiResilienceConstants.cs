namespace Koan.AI.Resilience;

/// <summary>
/// Literals owned by the AI resilience seam: retry defaults, transient status codes, bounded error-body limits,
/// header names that carry credentials, and the vendor error codes the failure classifier understands.
/// </summary>
internal static class AiResilienceConstants
{
    internal static class Defaults
    {
        public const bool Enabled = true;
        public const int MaxAttempts = 3;
        public const int MaxDelaySeconds = 30;
        public const int BaseDelayMilliseconds = 1000;

        /// <summary>How long a pooled connection lives before DNS is consulted again.</summary>
        public const int PooledConnectionLifetimeMinutes = 5;
    }

    internal static class Limits
    {
        public const int MinAttempts = 1;
        public const int MaxAttempts = 10;
        public const int MinDelaySeconds = 0;
        public const int MaxDelaySeconds = 300;
        public const int MinBaseDelayMilliseconds = 0;
        public const int MaxBaseDelayMilliseconds = 60000;

        /// <summary>The most bytes of an upstream error body that are ever read.</summary>
        public const int MaxErrorBodyBytes = 8192;

        /// <summary>The most characters of an upstream error message or code that reach an exception.</summary>
        public const int MaxProviderTextLength = 240;

        /// <summary>The HTTP error range a numeric vendor code (Gemini <c>error.code</c>) must fall in to count as a status.</summary>
        public const int MinErrorStatus = 400;
        public const int MaxErrorStatus = 599;
    }

    internal static class TransientStatus
    {
        public const int TooManyRequests = 429;
        public const int ServiceUnavailable = 503;

        /// <summary>Anthropic's non-standard "overloaded" status.</summary>
        public const int Overloaded = 529;
    }

    internal static class Headers
    {
        /// <summary>Millisecond retry hint some OpenAI-compatible servers send beside <c>Retry-After</c>.</summary>
        public const string RetryAfterMilliseconds = "retry-after-ms";

        public const string BearerScheme = "Bearer";

        public const string Cookie = "Cookie";

        /// <summary>The content header a replayed buffer recomputes from its own bytes rather than copying.</summary>
        public const string ContentLength = "Content-Length";

        /// <summary>
        /// Request headers whose values are credentials or account identifiers and are scrubbed by exact value from any
        /// provider text: an OpenAI 403 can echo the organization or project id the request named.
        /// </summary>
        public static readonly string[] Credentials =
        [
            "Authorization",
            "Proxy-Authorization",
            "x-api-key",
            "x-goog-api-key",
            "api-key",
            "OpenAI-Organization",
            "OpenAI-Project",
            Cookie
        ];
    }

    internal static class Query
    {
        /// <summary>Query parameters that may carry a credential (Gemini accepts <c>?key=</c>).</summary>
        public static readonly string[] CredentialParameters = ["key", "api_key", "apikey"];
    }

    internal static class Json
    {
        public const string Error = "error";
        public const string Type = "type";
        public const string Code = "code";
        public const string Message = "message";
        public const string Status = "status";
        public const string Details = "details";
        public const string Reason = "reason";
        public const string RetryDelay = "retryDelay";
        public const string ErrorEvent = "error";
        public const string SecondsSuffix = "s";
    }

    /// <summary>Vendor error identifiers that decide a failure kind regardless of the HTTP status.</summary>
    internal static class VendorCodes
    {
        // The numeric entries are GLM (Zhipu AI / Z.ai) business codes; they arrive as error.code.
        public static readonly string[] Overloaded = ["overloaded_error", "UNAVAILABLE", "server_overloaded", "1305"];
        public static readonly string[] RateLimited = ["rate_limit_error", "rate_limit_exceeded", "RESOURCE_EXHAUSTED", "1302"];
        public static readonly string[] Unauthenticated = ["authentication_error", "invalid_api_key", "UNAUTHENTICATED", "API_KEY_INVALID"];
        // credit_balance_exhausted: observed live from OpenAI on a 429 for an account whose prepaid balance ran out.
        public static readonly string[] Forbidden = ["permission_error", "PERMISSION_DENIED", "insufficient_quota", "billing_error", "credit_balance_exhausted", "1113", "1316", "1317"];
    }

    internal static class Redaction
    {
        public const string Replacement = "[redacted]";
    }

    internal static class Messages
    {
        public const string Unauthenticated = "rejected the configured credentials";
        public const string Forbidden = "refused the request for this account or key";
        public const string RateLimited = "is rate limiting this application";
        public const string Overloaded = "is temporarily overloaded";
        public const string InvalidRequest = "rejected the request as invalid";
        public const string NotFound = "could not find the requested model or resource";
        public const string Upstream = "failed to complete the request";
        public const string StreamFailure = "reported an error inside the response stream";
        public const string Unconfigured = "Check this provider's Koan:Ai configuration section.";
    }
}
