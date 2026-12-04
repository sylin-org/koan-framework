using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Connector.OpenAI.Infrastructure;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Options;
using Koan.AI.Resilience;
using Koan.Core.Failures;
using Koan.Core.Security;

namespace Koan.AI.Connector.OpenAI;

/// <summary>
/// GLM (Zhipu AI / Z.ai) on the OpenAI wire (Ai§2): routes under a base that keeps its own version
/// (<c>/api/paas/v4</c>), no model listing, embeddings on every host but <c>api.z.ai</c>, a vision model for image
/// requests, its numeric business codes, and where its key is found.
/// </summary>
internal static class GlmDialect
{
    public static OpenAiWireDialect Row(GlmOptions options)
    {
        var embeds = DocumentsEmbeddings(options.BaseUrl);
        var dimensions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            [Constants.Glm.EmbeddingModel] = Constants.Glm.EmbeddingDimensions,
            [Constants.Glm.EmbeddingModelV2] = Constants.Glm.EmbeddingDimensionsV2
        };
        return new OpenAiWireDialect
        {
            Id = Constants.Glm.Type,
            Name = Constants.Glm.DisplayName,
            ProductLabel = Constants.Glm.ProductLabel,
            Section = Constants.Glm.Section,
            SetupHint = Constants.Glm.SetupHint,
            StripVersionSuffix = false,
            ChatPath = Constants.Glm.ChatPath,
            EmbeddingsPath = embeds ? Constants.Glm.EmbeddingsPath : null,
            ModelsPath = null,
            VisionModel = string.IsNullOrWhiteSpace(options.VisionModel) ? null : options.VisionModel.Trim(),
            Failures = OpenAiWireDialect.Codes(
                ("1302", AdapterFailureKind.RateLimited),
                ("1305", AdapterFailureKind.Overloaded),
                ("1113", AdapterFailureKind.Forbidden),
                ("1316", AdapterFailureKind.Forbidden),
                ("1317", AdapterFailureKind.Forbidden)),
            // GLM documents no model listing, so no catalog entry states a model's limits: these are every model's.
            // embedding-3 takes at most 64 inputs.
            DefaultLimits = new()
            {
                Sees = true,
                CallsTools = true,
                MaxBatch = embeds ? 64 : null,
                Dimension = embeds && dimensions.TryGetValue(options.EmbeddingModel?.Trim() ?? "", out var dimension) ? dimension : null
            }
        };
    }

    /// <summary>The profile of the <c>glm</c> source: a cloud API at the configured base, serving the configured chat
    /// model and, where the endpoint documents embeddings, the embedding model.</summary>
    public static AiProfile Profile(OpenAiWireDialect dialect, GlmOptions options, AiRetryOptions retry)
    {
        var models = new Dictionary<AiVerb, string>();
        if (!string.IsNullOrWhiteSpace(options.DefaultModel)) models[AiVerb.Chat] = options.DefaultModel.Trim();
        if (dialect.EmbeddingsPath is not null && !string.IsNullOrWhiteSpace(options.EmbeddingModel))
            models[AiVerb.Embed] = options.EmbeddingModel.Trim();
        return OpenAiWireAdapterBase.Cloud(
            dialect,
            string.IsNullOrWhiteSpace(options.BaseUrl) ? Constants.Glm.BaseUrl : options.BaseUrl,
            Credential(options.ApiKey),
            retry,
            TimeSpan.FromSeconds(options.RequestTimeoutSeconds > 0 ? options.RequestTimeoutSeconds : Constants.Glm.RequestTimeoutSeconds),
            options.Priority,
            models);
    }

    /// <summary>Where the GLM key is found (R7, the one path): <c>Koan:Ai:Glm:ApiKey</c>, then <c>GLM_API_KEY</c>, then
    /// <c>ZHIPU_API_KEY</c>.</summary>
    public static CredentialResolver Credential(string? configured) => new CredentialResolver()
        .FromOptions(Constants.Glm.ApiKeyConfigurationKey, configured)
        .FromEnvironment(Constants.Glm.ApiKeyVariable, Constants.Glm.ApiKeyAliasVariable);

    /// <summary>Whether the GLM endpoint at <paramref name="baseUrl"/> documents <c>/embeddings</c>: every host except
    /// the international <c>api.z.ai</c>, whose API reference lists no embeddings route.</summary>
    private static bool DocumentsEmbeddings(string? baseUrl)
        => string.IsNullOrWhiteSpace(baseUrl) ||
           !Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri) ||
           !string.Equals(uri.Host, Constants.Glm.InternationalHost, StringComparison.OrdinalIgnoreCase);
}
