namespace Koan.AI.Connector.Gemini.Infrastructure;

internal static class Constants
{
    public const string Section = "Koan:Ai:Gemini";

    public static class Adapter
    {
        public const string Type = "gemini";
        public const string Name = "Google Gemini AI Provider";
    }

    public static class EnvVars
    {
        public const string GeminiApiKey = "GEMINI_API_KEY";
        public const string GoogleApiKey = "GOOGLE_API_KEY";
    }

    public static class Headers
    {
        public const string ApiKey = "x-goog-api-key";
    }

    public static class Defaults
    {
        public const string BaseUrl = "https://generativelanguage.googleapis.com";
        public const string DefaultModel = "gemini-2.5-flash";
        public const string EmbeddingModel = "gemini-embedding-001";
        public const string ImageModel = "gemini-2.5-flash-image";
        public const int Priority = 50;
        public const int RequestTimeoutSeconds = 120;
    }

    public static class LogActions
    {
        public const string Activation = "gemini.activation";
    }
}
