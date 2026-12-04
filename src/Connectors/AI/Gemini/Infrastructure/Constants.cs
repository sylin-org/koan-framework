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

    /// <summary>The Gemini CLI adapter (<c>gemini-cli</c>), bound from <c>Koan:Ai:GeminiCli</c>.</summary>
    public static class Cli
    {
        public const string Section = "Koan:Ai:GeminiCli";
        public const string Type = "gemini-cli";
        public const string DisplayName = "Google Gemini CLI";
        public const string Executable = "gemini";
        public const int Priority = 30;
        public const int TimeoutSeconds = 180;
        public const bool AllowInProduction = false;
    }

    /// <summary>The Antigravity CLI adapter (<c>agy</c>), bound from <c>Koan:Ai:Agy</c>.</summary>
    public static class Agy
    {
        public const string Section = "Koan:Ai:Agy";
        public const string Type = "agy";
        public const string DisplayName = "Google Antigravity CLI";
        public const string Executable = "agy";
        public const int Priority = 29;
        public const int TimeoutSeconds = 180;
        public const bool AllowInProduction = false;
    }

    /// <summary>The image both CLIs are asked to write into their working directory.</summary>
    public static class Poster
    {
        public const string FileName = "poster.png";
        public const string Instruction =
            "Generate ONE image for the prompt below and save it as poster.png in the current working directory. Reply ONLY with poster.png.\n\nPrompt: ";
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

    public static class Thinking
    {
        public const string ThinkingConfigField = "thinkingConfig";
        public const string ThinkingLevelField = "thinkingLevel";
        public const string ThinkingBudgetField = "thinkingBudget";
        public const string Gemini3ModelPrefix = "gemini-3";
    }
}
