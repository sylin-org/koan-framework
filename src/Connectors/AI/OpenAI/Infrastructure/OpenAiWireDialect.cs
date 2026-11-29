using Koan.AI.Contracts;

namespace Koan.AI.Connector.OpenAI.Infrastructure;

/// <summary>
/// The per-provider differences of an OpenAI chat-completions wire: provider id, relative paths under the configured
/// base, base normalization, credential environment fallbacks, structured-output mechanism, and the capabilities the
/// provider's own documentation backs. <see cref="OpenAi"/> reproduces the historical OpenAI wire byte for byte.
/// </summary>
internal sealed class OpenAiWireDialect
{
    private static readonly IReadOnlySet<string> OpenAiCapabilities =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            AiCapability.Chat,
            AiCapability.Embed,
            AiCapability.BatchEmbed,
            AiCapability.Vision,
            AiCapability.Streaming,
            AiCapability.Tools,
            AiCapability.JsonMode,
            AiCapability.JsonSchema,
            AiCapability.PdfIn,
            AiCapability.AudioIn,
            AiCapability.Imagine,
            AiCapability.Edit,
            AiCapability.Transcribe,
            AiCapability.Speak,
            AiCapability.ModelList
        };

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
        Capabilities = OpenAiCapabilities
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

    /// <summary>The capabilities this provider documents.</summary>
    public required IReadOnlySet<string> Capabilities { get; init; }

    /// <summary>The GLM wire: <c>/api/paas/v4</c> base kept intact, <c>chat/completions</c> and (on the mainland
    /// endpoint) <c>embeddings</c>, <c>json_object</c> structured output, <c>GLM_API_KEY</c> then <c>ZHIPU_API_KEY</c>.</summary>
    /// <param name="baseUrl">The configured GLM base URL; the api.z.ai host documents no embeddings route.</param>
    /// <param name="visionModel">The configured vision model, or null.</param>
    public static OpenAiWireDialect Glm(string? baseUrl, string? visionModel)
    {
        var embeddingsDocumented = DocumentsEmbeddings(baseUrl);
        var capabilities = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            AiCapability.Chat,
            AiCapability.Streaming,
            AiCapability.Tools,
            AiCapability.JsonMode,
            AiCapability.Vision
        };

        if (embeddingsDocumented)
        {
            capabilities.Add(AiCapability.Embed);
            capabilities.Add(AiCapability.BatchEmbed);
        }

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
            Capabilities = capabilities
        };
    }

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
