using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;
using Koan.Core.Nodes;

namespace Koan.AI.Connector.OpenAI;

/// <summary>
/// Provider <c>glm</c> (Zhipu AI / Z.ai): the layer's OpenAI wire under <see cref="GlmDialect"/>, with only what GLM
/// documents as its shape (Ai§4). It chats, streams and takes tools; it is no <see cref="INativeSchema"/> (a schema
/// travels as an instruction with <c>json_object</c>) and no <see cref="IAiModelCatalog"/> (GLM lists no models, so its
/// catalog is its default models and claims no authority). It is its own adapter type so the provider plan can hold it
/// beside <c>openai</c>.
/// </summary>
internal class GlmAdapter : OpenAiWireAdapterBase
{
    public static GlmAdapter Create(GlmOptions options, AiRetryOptions retry, AdapterGraph graph)
    {
        var dialect = GlmDialect.Row(options);
        return dialect.EmbeddingsPath is null
            ? new GlmAdapter(dialect, options, retry, graph)
            : new GlmEmbeddingAdapter(dialect, options, retry, graph);
    }

    private GlmAdapter(OpenAiWireDialect dialect, GlmOptions options, AiRetryOptions retry, AdapterGraph graph)
        : base(dialect, GlmDialect.Profile(dialect, options, retry), graph)
    {
    }
    /// <summary>The GLM adapter on an endpoint that documents <c>/embeddings</c> (the mainland host).</summary>
    private sealed class GlmEmbeddingAdapter(OpenAiWireDialect dialect, GlmOptions options, AiRetryOptions retry, AdapterGraph graph)
        : GlmAdapter(dialect, options, retry, graph), IEmbed
    {
        Task<AiEmbeddingsResponse> IEmbed.Embed(AiEmbeddingsRequest request, CancellationToken ct)
            => EmbedOnWire(request, ct);
    }
}
