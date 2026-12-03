using Koan.AI.Contracts.Models;

namespace Koan.AI.Connector.OpenAI.Infrastructure;

/// <summary>
/// The per-provider differences of an OpenAI chat-completions wire: provider id, relative paths under the configured
/// base, base normalization, credential environment fallbacks, structured-output mechanism, and the capabilities the
/// provider's own documentation backs. <see cref="OpenAi"/> reproduces the historical OpenAI wire byte for byte.
/// </summary>
internal sealed class OpenAiWireDialect
{
    /// <summary>The OpenAI Cloud API wire (<c>/v1/...</c>, strict JSON Schema, <c>OPENAI_API_KEY</c>).</summary>
    public static OpenAiWireDialect OpenAi { get; } = new()
    {
        Id = Constants.Adapter.Type,
        Name = Constants.Adapter.AdapterName,
        ProductLabel = Constants.Adapter.ProductLabel,
        SetupHint = Constants.Adapter.SetupHint,
        DefaultBaseUrl = Constants.Defaults.BaseUrl,
        StripVersionSuffix = true,
        ApiKeyEnvironmentVariables = [Constants.EnvironmentVariables.ApiKey],
        ChatPath = Constants.Adapter.ChatPath,
        EmbeddingsPath = Constants.Adapter.EmbeddingsPath,
        ModelsPath = Constants.Adapter.ModelsPath,
        StructuredOutput = OpenAiStructuredOutputMode.StrictJsonSchema,
        SendsAccountHeaders = true,
        ApiKeyConfigurationKey = Constants.Section + ":ApiKey",
        KeylessOnCustomBase = true,
        ServesMedia = true,
        // /v1/embeddings takes at most 2048 inputs.
        DefaultLimits = new() { Sees = true, Hears = true, Reads = true, CallsTools = true, Constrains = true, MaxBatch = 2048 }
    };

    /// <summary>The provider id, adapter id, and failure provider name.</summary>
    public required string Id { get; init; }

    /// <summary>The adapter display name.</summary>
    public required string Name { get; init; }

    /// <summary>The product word used in corrective messages (for example <c>OpenAI</c> or <c>GLM</c>).</summary>
    public required string ProductLabel { get; init; }

    /// <summary>The corrective credential sentence passed to the shared failure helper.</summary>
    public required string SetupHint { get; init; }

    /// <summary>The base URL used when neither the client nor the options carry one.</summary>
    public required string DefaultBaseUrl { get; init; }

    /// <summary>Whether a trailing <c>/v1</c> on the base is removed before the <c>v1/...</c> paths are appended.</summary>
    public bool StripVersionSuffix { get; init; }

    /// <summary>Environment variables consulted in order when the options carry no API key.</summary>
    public required IReadOnlyList<string> ApiKeyEnvironmentVariables { get; init; }

    /// <summary>The chat-completions path relative to the base.</summary>
    public required string ChatPath { get; init; }

    /// <summary>The embeddings path relative to the base, or null when the provider documents none.</summary>
    public string? EmbeddingsPath { get; init; }

    /// <summary>The model-listing path relative to the base, or null when the provider documents none.</summary>
    public string? ModelsPath { get; init; }

    /// <summary>How a requested JSON Schema is carried.</summary>
    public OpenAiStructuredOutputMode StructuredOutput { get; init; }

    /// <summary>Whether <c>OpenAI-Organization</c> and <c>OpenAI-Project</c> headers are sent.</summary>
    public bool SendsAccountHeaders { get; init; }

    /// <summary>The model substituted for the text default when a request carries image content, or null.</summary>
    public string? VisionModel { get; init; }

    /// <summary>The limits this provider documents for a model its catalog does not list.</summary>
    public required AiModelLimits DefaultLimits { get; init; }

    /// <summary>The configuration key the options' API key is bound from, reported as the credential's source.</summary>
    public required string ApiKeyConfigurationKey { get; init; }

    /// <summary>Whether a custom base URL (a keyless proxy or compatible server) makes the key optional.</summary>
    public bool KeylessOnCustomBase { get; init; }

    /// <summary>Whether the provider serves image, transcription and speech models beside chat and embeddings.</summary>
    public bool ServesMedia { get; init; }

    /// <summary>The GLM wire: <c>/api/paas/v4</c> base kept intact, <c>chat/completions</c> and (on the mainland
    /// endpoint) <c>embeddings</c>, <c>json_object</c> structured output, <c>GLM_API_KEY</c> then <c>ZHIPU_API_KEY</c>.</summary>
    /// <param name="baseUrl">The configured GLM base URL; the api.z.ai host documents no embeddings route.</param>
    /// <param name="visionModel">The configured vision model, or null.</param>
    public static OpenAiWireDialect Glm(string? baseUrl, string? visionModel)
    {
        var embeddingsDocumented = DocumentsEmbeddings(baseUrl);
        return new OpenAiWireDialect
        {
            Id = Constants.Glm.Type,
            Name = Constants.Glm.DisplayName,
            ProductLabel = Constants.Glm.ProductLabel,
            SetupHint = Constants.Glm.SetupHint,
            DefaultBaseUrl = Constants.Glm.BaseUrl,
            StripVersionSuffix = false,
            ApiKeyEnvironmentVariables = [Constants.Glm.ApiKeyVariable, Constants.Glm.ApiKeyAliasVariable],
            ChatPath = Constants.Glm.ChatPath,
            EmbeddingsPath = embeddingsDocumented ? Constants.Glm.EmbeddingsPath : null,
            ModelsPath = null,
            StructuredOutput = OpenAiStructuredOutputMode.JsonObjectWithSchemaInstruction,
            SendsAccountHeaders = false,
            VisionModel = string.IsNullOrWhiteSpace(visionModel) ? null : visionModel.Trim(),
            ApiKeyConfigurationKey = Constants.Glm.ApiKeyConfigurationKey,
            // GLM embedding-3 takes at most 64 inputs.
            DefaultLimits = new() { Sees = true, CallsTools = true, MaxBatch = embeddingsDocumented ? 64 : null }
        };
    }

    /// <summary>The dimension of the embedding model <paramref name="model"/> of this provider, or null when it is not
    /// one the provider documents.</summary>
    public int? EmbeddingDimension(string? model) => (Id, model?.Trim().ToLowerInvariant()) switch
    {
        (Constants.Glm.Type, Constants.Glm.EmbeddingModel) => Constants.Glm.EmbeddingDimensions,
        (Constants.Glm.Type, Constants.Glm.EmbeddingModelV2) => Constants.Glm.EmbeddingDimensionsV2,
        (Constants.Adapter.Type, "text-embedding-3-large") => 3072,
        (Constants.Adapter.Type, "text-embedding-3-small" or "text-embedding-ada-002") => 1536,
        _ => null
    };

    /// <summary>Whether the GLM endpoint at <paramref name="baseUrl"/> documents <c>/embeddings</c>: every host except
    /// the international <c>api.z.ai</c>, whose API reference lists no embeddings route.</summary>
    public static bool DocumentsEmbeddings(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl) ||
            !Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri))
        {
            return true;
        }

        return !string.Equals(uri.Host, Constants.Glm.InternationalHost, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The first configured key: <paramref name="configured"/>, else each environment fallback in order.</summary>
    public string? ResolveApiKey(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.Trim();
        }

        foreach (var variable in ApiKeyEnvironmentVariables)
        {
            var value = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }
}
