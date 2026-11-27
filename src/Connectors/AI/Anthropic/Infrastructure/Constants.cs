namespace Koan.AI.Connector.Anthropic.Infrastructure;

internal static class Constants
{
    public const string Section = "Koan:Ai:Anthropic";

    public static class Configuration
    {
        public const string ConnectionStringName = "Anthropic";
    }

    public static class EnvironmentVariables
    {
        public const string ApiKey = "ANTHROPIC_API_KEY";
    }

    public static class Defaults
    {
        public const string BaseUrl = "https://api.anthropic.com";
        public const string AnthropicVersion = "2023-06-01";
        public const string DefaultModel = "claude-sonnet-4-5";
        public const int DefaultMaxTokens = 4096;
        public const bool EnablePromptCaching = true;
        public const int PromptCacheMinLength = 1024;
        public const int Priority = 50;
        public const int RequestTimeoutSeconds = 120;
    }

    public static class Adapter
    {
        public const string Type = "anthropic";
        public const string MessagesPath = "v1/messages";
        public const string ModelsPath = "v1/models";
        public const string StructuredOutputToolName = "__koan_structured_output";
    }

    public static class Headers
    {
        public const string ApiKey = "x-api-key";
        public const string AnthropicVersion = "anthropic-version";
    }

    public static class LogActions
    {
        public const string Activation = "anthropic.activation";
    }
}
