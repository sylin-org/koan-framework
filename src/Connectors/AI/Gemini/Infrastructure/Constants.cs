namespace Koan.AI.Connector.Gemini.Infrastructure;

internal static class Constants
{
    public const string Section = "Koan:Ai:Gemini";

    public static class Adapter
    {
        public const string Type = "gemini";
        public const string Name = "Google Gemini AI Provider";
        public const string SetupHint = "Set Koan:Ai:Gemini:ApiKey, GEMINI_API_KEY, or GOOGLE_API_KEY to enable Gemini Cloud API";
    }

    /// <summary>The REST routes, relative to the base URL: <c>{Models}/{model}:{method}</c>.</summary>
    public static class Paths
    {
        public const string Models = "v1beta/models";
        public const string Generate = "generateContent";
        public const string Stream = "streamGenerateContent?alt=sse";
        public const string Embed = "batchEmbedContents";
    }

    public static class Messages
    {
        /// <summary>{0} = provider id, {1} = model, {2} = Gemini's block reason or finish reason.</summary>
        public const string ImageBlocked =
            "AI provider '{0}' blocked the image request to '{1}' ({2}) and returned no image. " +
            "Change the prompt or the reference image, or pass safetySettings through the request's VendorOptions.";
    }

    public static class Cli
    {
        public const string Type = "gemini-cli";
        public const string DisplayName = "Google Gemini CLI";
        public const string DefaultSentinelModel = "default";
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
        public const int CliPriority = 30;
        public const bool AllowCliInProduction = false;
        public const string CliExecutable = "gemini";
        public const int RequestTimeoutSeconds = 120;
        public const int CliTimeoutSeconds = 180;
    }

    public static class Thinking
    {
        public const string ThinkingConfigField = "thinkingConfig";
        public const string ThinkingLevelField = "thinkingLevel";
        public const string ThinkingBudgetField = "thinkingBudget";
        public const string Gemini3ModelPrefix = "gemini-3";
    }
}
