namespace Koan.AI.Connector.OpenAI.Infrastructure;

internal static class Constants
{
    public const string Section = "Koan:Ai:OpenAI";

    public static class Configuration
    {
        public const string ConnectionStringName = "OpenAI";
    }

    public static class EnvironmentVariables
    {
        public const string ApiKey = "OPENAI_API_KEY";
    }

    public static class Defaults
    {
        public const string BaseUrl = "https://api.openai.com";
        public const string DefaultModel = "gpt-4.1-mini";
        public const string EmbeddingModel = "text-embedding-3-small";
        public const string ImageModel = "gpt-image-1";
        public const string TranscribeModel = "gpt-4o-mini-transcribe";
        public const string SpeakModel = "gpt-4o-mini-tts";
        public const string DefaultVoice = "alloy";
        public const int Priority = 52;
        public const int CliPriority = 31;
        public const string Transport = "auto";
        public const bool AllowCliInProduction = false;
        public const string CliExecutable = "codex";
        public const int RequestTimeoutSeconds = 120;
        public const int CliTimeoutSeconds = 180;
    }

    public static class Adapter
    {
        public const string Type = "openai";
        public const string DisplayName = "OpenAI Cloud API";
        public const string ChatPath = "v1/chat/completions";
        public const string EmbeddingsPath = "v1/embeddings";
        public const string ImagesGenerationsPath = "v1/images/generations";
        public const string ImagesEditsPath = "v1/images/edits";
        public const string AudioTranscriptionsPath = "v1/audio/transcriptions";
        public const string AudioSpeechPath = "v1/audio/speech";
        public const string ModelsPath = "v1/models";
        public const string SetupHint = "Set OPENAI_API_KEY to enable OpenAI Cloud API";
    }

    public static class Cli
    {
        public const string Type = "openai-cli";
        public const string DisplayName = "OpenAI Codex CLI";
        public const string Endpoint = "cli://codex";
        public const string Member = "openai-cli::local";
        public const string Origin = "cli";
        public const string Policy = "Fallback";
        public const string DefaultSentinelModel = "default";
        public const string SetupHint = "Install @openai/codex and run 'codex login'";
    }

    public static class Headers
    {
        public const string Organization = "OpenAI-Organization";
        public const string Project = "OpenAI-Project";
    }

    public static class LogActions
    {
        public const string Activation = "openai.activation";
        public const string CliActivation = "openai.cli.activation";
    }
}
