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
        public const int RequestTimeoutSeconds = 120;
    }

    public static class Adapter
    {
        public const string Type = "openai";
        public const string ImagesGenerationsPath = "v1/images/generations";
        public const string ImagesEditsPath = "v1/images/edits";
        public const string AudioTranscriptionsPath = "v1/audio/transcriptions";
        public const string AudioSpeechPath = "v1/audio/speech";
        public const string SetupHint = "Set Koan:Ai:OpenAI:ApiKey or the OPENAI_API_KEY environment variable to enable OpenAI Cloud API";
        public const string ProductLabel = "OpenAI";
        public const string AdapterName = "OpenAI AI Provider";
    }

    /// <summary>GLM (Zhipu AI / Z.ai) served through the OpenAI wire with its own provider id.</summary>
    public static class Glm
    {
        public const string Section = "Koan:Ai:Glm";
        public const string Type = "glm";
        public const string DisplayName = "GLM (Zhipu AI / Z.ai) Cloud API";
        public const string ProductLabel = "GLM";

        // Official endpoints (verified 2026-11-28): https://docs.bigmodel.cn/api-reference and
        // https://docs.z.ai/api-reference/introduction. Paths are appended to the /api/paas/v4 base.
        public const string BaseUrl = "https://open.bigmodel.cn/api/paas/v4";
        public const string InternationalHost = "api.z.ai";
        public const string ChatPath = "chat/completions";
        public const string EmbeddingsPath = "embeddings";

        // Model ids present in both the open.bigmodel.cn and api.z.ai chat-completions model enums.
        public const string DefaultModel = "glm-5.1";
        public const string VisionModel = "glm-5.3-flash";

        // Documented only by open.bigmodel.cn (/paas/v4/embeddings): embedding-3 defaults to 2048 dimensions
        // (256, 512, 1024, 2048 selectable); embedding-2 is fixed at 1024.
        public const string EmbeddingModel = "embedding-3";
        public const string EmbeddingModelV2 = "embedding-2";
        public const int EmbeddingDimensions = 2048;
        public const int EmbeddingDimensionsV2 = 1024;

        public const int Priority = 49;
        public const int RequestTimeoutSeconds = 120;

        public const string ApiKeyVariable = "GLM_API_KEY";
        public const string ApiKeyAliasVariable = "ZHIPU_API_KEY";
        public const string ApiKeyConfigurationKey = "Koan:Ai:Glm:ApiKey";
        public const string BaseUrlConfigurationKey = "Koan:Ai:Glm:BaseUrl";
        public const string DefaultModelConfigurationKey = "Koan:Ai:Glm:DefaultModel";
        public const string VisionModelConfigurationKey = "Koan:Ai:Glm:VisionModel";
        public const string EmbeddingModelConfigurationKey = "Koan:Ai:Glm:EmbeddingModel";

        public const string SetupHint = "Set Koan:Ai:Glm:ApiKey, or the GLM_API_KEY (alias ZHIPU_API_KEY) environment variable, to enable the GLM Cloud API";
        public const string CredentialSourceNone = "none";
    }

    /// <summary>The Codex CLI adapter (<c>openai-cli</c>), bound from <c>Koan:Ai:OpenAiCli</c>.</summary>
    public static class Cli
    {
        public const string Section = "Koan:Ai:OpenAiCli";
        public const string Type = "openai-cli";
        public const string DisplayName = "OpenAI Codex CLI";
        public const string DefaultSentinelModel = "default";
        public const string Executable = "codex";
        public const int Priority = 31;
        public const int TimeoutSeconds = 180;
        public const bool AllowInProduction = false;
    }

    public static class Headers
    {
        public const string Organization = "OpenAI-Organization";
        public const string Project = "OpenAI-Project";
    }
}
