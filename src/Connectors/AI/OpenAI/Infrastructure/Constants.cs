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
        public const int Priority = 50;
        public const int RequestTimeoutSeconds = 120;
    }

    public static class Adapter
    {
        public const string Type = "openai";
        public const string ChatPath = "v1/chat/completions";
        public const string EmbeddingsPath = "v1/embeddings";
        public const string ImagesGenerationsPath = "v1/images/generations";
        public const string ImagesEditsPath = "v1/images/edits";
        public const string AudioTranscriptionsPath = "v1/audio/transcriptions";
        public const string AudioSpeechPath = "v1/audio/speech";
        public const string ModelsPath = "v1/models";
    }

    public static class Headers
    {
        public const string Organization = "OpenAI-Organization";
        public const string Project = "OpenAI-Project";
    }

    public static class LogActions
    {
        public const string Activation = "openai.activation";
    }
}
