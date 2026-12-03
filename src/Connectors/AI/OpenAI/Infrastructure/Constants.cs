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
        public const string SetupHint = "Set Koan:Ai:OpenAI:ApiKey or the OPENAI_API_KEY environment variable to enable OpenAI Cloud API";
        public const string ProductLabel = "OpenAI";
        public const string AdapterName = "OpenAI AI Provider";
        public const string VersionSuffix = "/v1";

        // Inspection detail for a dialect whose provider documents no model-listing route (GLM).
        public const string UnprobedInspectionDetail = "The provider documents no model-listing or free probe route; the configured models are listed, and neither the key nor the endpoint was network-verified.";
    }

    /// <summary>GLM (Zhipu AI / Z.ai) served through the OpenAI wire with its own provider id.</summary>
    public static class Glm
    {
        public const string Section = "Koan:Ai:Glm";
        public const string Type = "glm";
        public const string DisplayName = "GLM (Zhipu AI / Z.ai) Cloud API";
        public const string ProductLabel = "GLM";
        public const string Transport = "cloud";
        public const string Origin = "explicit-config";

        // Official endpoints (verified 2026-11-28): https://docs.bigmodel.cn/api-reference and
        // https://docs.z.ai/api-reference/introduction. Paths are appended to the /api/paas/v4 base.
        public const string BaseUrl = "https://open.bigmodel.cn/api/paas/v4";
        public const string InternationalBaseUrl = "https://api.z.ai/api/paas/v4";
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
        public const string InactiveDetail = "No GLM API key configured (Koan:Ai:Glm:ApiKey, GLM_API_KEY, or ZHIPU_API_KEY).";
        public const string EmbeddingsUndocumentedDetail = "The api.z.ai endpoint documents no /embeddings route; Embed is not advertised.";
        public const string CredentialSourceNone = "none";

        // GLM documents only text and json_object for response_format; a requested JSON Schema is carried as an
        // instruction (not provider-enforced) next to json_object.
        public const string SchemaInstructionPrefix = "Respond only with a single JSON object that conforms to this JSON Schema";
    }

    /// <summary>Operation words used in model-resolution errors and failure log lines.</summary>
    public static class Operations
    {
        public const string Chat = "chat";
        public const string Stream = "stream";
        public const string Embedding = "embedding";
        public const string Imagine = "imagine";
        public const string Edit = "edit";
        public const string Transcribe = "transcribe";
        public const string Speak = "speak";
        public const string Models = "models";
    }

    public static class MessageParts
    {
        public const string Image = "image";
        public const string ImageMimePrefix = "image/";
        public const string SystemRole = "system";
    }

    public static class ServerSentEvents
    {
        public const string DataField = "data:";
        public const string EventField = "event:";
        public const string Done = "[DONE]";
    }

    public static class ResponseFormats
    {
        public const string JsonObject = "json_object";
        public const string JsonSchema = "json_schema";
        public const string Json = "json";
        public const string Text = "text";
        public const string DefaultSchemaName = "koan_output";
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
        /// <summary>The header the key is sent in, as <c>Bearer &lt;key&gt;</c>.</summary>
        public const string Authorization = "Authorization";
        public const string BearerScheme = "Bearer";
        public const string Organization = "OpenAI-Organization";
        public const string Project = "OpenAI-Project";
    }

    public static class LogActions
    {
        public const string Activation = "openai.activation";
        public const string CliActivation = "openai.cli.activation";
        public const string GlmActivation = "glm.activation";
    }

    public static class Reasoning
    {
        public const string ReasoningEffortField = "reasoning_effort";
        public const string TemperatureField = "temperature";
        public const string TopPField = "top_p";

        public static readonly string[] ReasoningModelPrefixes =
        [
            "o1",
            "o3",
            "o4"
        ];
    }
}
