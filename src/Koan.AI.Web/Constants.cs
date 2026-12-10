namespace Koan.AI.Web;

internal static class Constants
{
    internal static class Configuration
    {
        public const string Section = "Koan:AI:Web";
    }

    internal static class Routes
    {
        public const string Base = "ai";
        public const string Health = "health";
        public const string Chat = "chat";
        public const string ChatStream = "chat/stream";
        public const string Embeddings = "embeddings";
        public const string Adapters = "adapters";
        public const string Models = "models";
        public const string Capabilities = "capabilities";
        public const string AdapterModelInstall = "adapters/{adapterId}/models/install";
        public const string AdapterModelRefresh = "adapters/{adapterId}/models/refresh";
        public const string AdapterModelFlush = "adapters/{adapterId}/models/flush";
        public const string Ocr = "ocr";
        public const string Sources = "sources";
        public const string SourcesSelect = "sources/select";
    }

    /// <summary>Stable Problem words for hosted-provider failures mapped at the controller boundary.</summary>
    internal static class ProviderProblemWords
    {
        public const string Unauthenticated = "provider-unauthenticated";
        public const string Forbidden = "provider-forbidden";
        public const string RateLimited = "provider-rate-limited";
        public const string Overloaded = "provider-overloaded";
        public const string InvalidRequest = "provider-invalid-request";
        public const string NotFound = "provider-not-found";
        public const string Failed = "provider-failed";
    }

    /// <summary>AI-0050: the Problem word of a caller's prompt the router would not send to a source that can act on its
    /// host.</summary>
    internal static class ReachProblem
    {
        public const string Word = "ai-reach-refused";
        public const string Source = "source";
    }

    /// <summary>The sentences a Problem carries outside Development, where the corrective detail is withheld.</summary>
    internal static class ProviderProblemMessages
    {
        public const string Misconfigured = "The AI provider rejected this server's credentials. The server is misconfigured; contact its operator.";
        public const string RateLimited = "The AI provider is rate limiting this server. Try again later.";
        public const string Overloaded = "The AI provider is temporarily unavailable. Try again later.";
        public const string InvalidRequest = "The AI provider rejected the request as invalid.";
        public const string Failed = "The AI provider failed to complete the request.";
    }

    /// <summary>The <c>errors</c> keys a Development Problem carries for a provider failure.</summary>
    internal static class ProviderProblemErrors
    {
        public const string Node = "node";
        public const string ProviderCode = "providerCode";
    }
}
