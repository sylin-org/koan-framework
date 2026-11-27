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
        public const int Priority = 51;
        public const int CliPriority = 32;
        public const string Transport = "auto";
        public const bool AllowCliInProduction = false;
        public const string CliExecutable = "claude";
        public const int RequestTimeoutSeconds = 120;
        public const int CliTimeoutSeconds = 180;
    }

    public static class Adapter
    {
        public const string Type = "anthropic";
        public const string DisplayName = "Anthropic Cloud API";
        public const string MessagesPath = "v1/messages";
        public const string ModelsPath = "v1/models";
        public const string StructuredOutputToolName = "__koan_structured_output";
        public const string SetupHint = "Set ANTHROPIC_API_KEY to enable Anthropic Cloud API";
    }

    public static class Cli
    {
        public const string Type = "anthropic-cli";
        public const string DisplayName = "Anthropic Claude CLI";
        public const string Endpoint = "cli://claude";
        public const string Member = "anthropic-cli::local";
        public const string Origin = "cli";
        public const string Policy = "Fallback";
        public const string DefaultSentinelModel = "default";
        public const string SetupHint = "Install @anthropic-ai/claude-code and run 'claude login'";
    }

    public static class Headers
    {
        public const string ApiKey = "x-api-key";
        public const string AnthropicVersion = "anthropic-version";
    }

    public static class LogActions
    {
        public const string Activation = "anthropic.activation";
        public const string CliActivation = "anthropic.cli.activation";
    }
}
