using Koan.Core.Hosting.Bootstrap;

namespace Koan.AI.Connector.OpenAI.Infrastructure;

/// <summary>Startup facts the package publishes for provider <c>glm</c>. No credential value is ever published.</summary>
internal static class GlmProvenanceItems
{
    internal static readonly ProvenanceItem BaseUrl = new(
        "AiGlmBaseUrl",
        "GLM Base URL",
        "GLM chat-completions base including /api/paas/v4 (Koan:Ai:Glm:BaseUrl); https://open.bigmodel.cn/api/paas/v4 or https://api.z.ai/api/paas/v4.",
        DefaultValue: Constants.Glm.BaseUrl);

    internal static readonly ProvenanceItem DefaultModel = new(
        "AiGlmDefaultModel",
        "GLM Default Model",
        "Chat model used when a request names none (Koan:Ai:Glm:DefaultModel).",
        DefaultValue: Constants.Glm.DefaultModel);

    internal static readonly ProvenanceItem VisionModel = new(
        "AiGlmVisionModel",
        "GLM Vision Model",
        "Model used for image-bearing requests that name only the text default (Koan:Ai:Glm:VisionModel).",
        DefaultValue: Constants.Glm.VisionModel);

    internal static readonly ProvenanceItem EmbeddingModel = new(
        "AiGlmEmbeddingModel",
        "GLM Embedding Model",
        "Embedding model on endpoints that document /embeddings (Koan:Ai:Glm:EmbeddingModel).",
        DefaultValue: Constants.Glm.EmbeddingModel);

    internal static readonly ProvenanceItem CredentialSource = new(
        "AiGlmCredentialSource",
        "GLM Credential Source",
        "Where the GLM key comes from: Koan:Ai:Glm:ApiKey, GLM_API_KEY, ZHIPU_API_KEY, or none (provider inactive). The value is never published.",
        DefaultValue: Constants.Glm.CredentialSourceNone);
}
