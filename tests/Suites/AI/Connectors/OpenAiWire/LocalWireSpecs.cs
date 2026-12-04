using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;
using Koan.Core.Failures;

namespace Koan.AI.Connectors.Testing.OpenAiWire;

/// <summary>
/// The shared wire cells, plus what the layer's wire owes a local server's adapter beyond them: embedding answers
/// carry the input tokens the server counted (RA17), an answer with no vector is a failure, never an empty success
/// (RA4), and catalog entries state the dialect's limits (RA10).
/// </summary>
public abstract class LocalWireSpecs : OpenAiCompatibleWireSpecs
{
    [Fact]
    public async Task Embed_reports_the_input_tokens_the_server_counted()
    {
        Server.Enqueue("POST", Profile.EmbeddingsPath, AiWireResponse.Json(
            ChatCompletionsWire.Embeddings(Profile.EmbeddingModel, [0.1f, 0.2f])));
        var adapter = (IEmbed)await CreateAdapter();

        var response = await adapter.Embed(new AiEmbeddingsRequest { Model = Profile.EmbeddingModel, Input = ["alpha"] }, Ct);

        response.TokensIn.Should().Be(4, "the answer's usage.prompt_tokens is the call's input");
    }

    [Fact]
    public async Task Embed_answer_with_no_vector_fails_InvalidResponse()
    {
        Server.Enqueue("POST", Profile.EmbeddingsPath, AiWireResponse.Json(
            $$"""{"object":"list","data":[],"model":"{{Profile.EmbeddingModel}}"}"""));
        var adapter = (IEmbed)await CreateAdapter();

        var act = () => adapter.Embed(new AiEmbeddingsRequest { Model = Profile.EmbeddingModel, Input = ["alpha"] }, Ct);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.InvalidResponse);
        failure.NodeId.Should().Be(AiFailure.NodeIdOf(Profile.ProviderId));
        Sent.Should().ContainSingle("an empty answer is not retried");
    }

    [Fact]
    public async Task Catalog_entries_state_the_dialects_limits()
    {
        var catalog = (IAiModelCatalog)await CreateAdapter();

        var models = await catalog.ListModels(Ct);

        models.Select(static m => m.Name).Should().Equal(Profile.ListedModels);
        models.Should().OnlyContain(m => m.AdapterId == Profile.ProviderId);
        models.Should().OnlyContain(static m => m.Limits != null && m.Limits.Constrains);
    }
}
