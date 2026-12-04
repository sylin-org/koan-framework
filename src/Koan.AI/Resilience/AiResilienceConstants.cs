using Koan.Core.Failures;

namespace Koan.AI.Resilience;

/// <summary>
/// Literals owned by the AI resilience seam: retry defaults, bounded error-body limits, header names that carry
/// credentials, and the vendor error codes and statuses the failure classifier understands.
/// </summary>
internal static class AiResilienceConstants
{
    internal static class Defaults
    {
        public const bool Enabled = true;
        public const int MaxAttempts = 3;
        public const int MaxDelaySeconds = 30;
        public const int BaseDelayMilliseconds = 1000;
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

    internal static class Headers
    {
        /// <summary>
        /// Request headers whose values are credentials or account identifiers, declared secret in every AI
        /// provider's <see cref="Koan.Core.Http.HttpProfile"/> so they are scrubbed by exact value from a captured error
        /// body: an OpenAI 403 can echo the organization or project id the request named.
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
            "Cookie"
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

    internal static class Messages
    {
        public const string Unauthenticated = "rejected the configured credentials";
        public const string Forbidden = "refused the request for this account or key";
        public const string RateLimited = "is rate limiting this application";
        public const string Overloaded = "is temporarily overloaded";
        public const string InvalidRequest = "rejected the request as invalid";
        public const string NotFound = "could not find the requested model or resource";
        public const string Upstream = "failed to complete the request";
        public const string Unreachable = "could not be reached";
        public const string Timeout = "did not answer within the configured timeout";
        public const string StreamFailure = "reported an error inside the response stream";
        public const string Unconfigured = "Check this provider's Koan:Ai configuration section.";
    }
}
