namespace Koan.AI.Connector.Gemini.Infrastructure;

internal static class Constants
{
    public const string Section = "Koan:Ai:Gemini";

    public static class Adapter
    {
        public const string Type = "gemini";
        public const string Name = "Google Gemini AI Provider";
        public const string DisplayName = "Google Gemini Cloud API";
        public const string SetupHint = "Set Koan:Ai:Gemini:ApiKey, GEMINI_API_KEY, or GOOGLE_API_KEY to enable Gemini Cloud API";
    }

    /// <summary>Operation names used in failure log lines.</summary>
    public static class Operations
    {
        public const string Chat = "chat";
        public const string Stream = "stream";
        public const string Embed = "embeddings";
        public const string Imagine = "imagine";
        public const string Edit = "edit";
        public const string ListModels = "list-models";
    }

    /// <summary>Gemini REST response members the adapter inspects beyond content parts.</summary>
    public static class Wire
    {
        public const string Candidates = "candidates";
        public const string PromptFeedback = "promptFeedback";
        public const string BlockReason = "blockReason";
        public const string UnknownBlockReason = "BLOCK_REASON_UNSPECIFIED";
        public const int MaxBlockReasonLength = 64;
    }

    public static class Messages
    {
        /// <summary>{0} = provider id, {1} = Gemini <c>promptFeedback.blockReason</c>.</summary>
        public const string PromptBlocked =
            "AI provider '{0}' blocked the prompt (promptFeedback.blockReason {1}) and returned no candidates. " +
            "Rephrase the prompt, or pass safetySettings through AiPromptOptions.VendorOptions.";
    }

    public static class Cli
    {
        public const string Type = "gemini-cli";
        public const string DisplayName = "Google Gemini CLI";
        public const string Endpoint = "cli://gemini";
        public const string Member = "gemini-cli::local";
        public const string Origin = "cli";
        public const string Policy = "Fallback";
        public const string DefaultSentinelModel = "default";
        public const string SetupHint = "Install @google/gemini-cli (or Antigravity CLI 'agy') and sign in";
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
        public const string Transport = "auto";
        public const bool AllowCliInProduction = false;
        public const string CliExecutable = "gemini";
        public const int RequestTimeoutSeconds = 120;
        public const int CliTimeoutSeconds = 180;
    }

    public static class LogActions
    {
        public const string Activation = "gemini.activation";
        public const string CliActivation = "gemini.cli.activation";
    }

    public static class Thinking
    {
        public const string ThinkingConfigField = "thinkingConfig";
        public const string ThinkingLevelField = "thinkingLevel";
        public const string ThinkingBudgetField = "thinkingBudget";
        public const string Gemini3ModelPrefix = "gemini-3";
    }
}
