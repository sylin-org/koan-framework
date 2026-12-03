using Koan.AI.Connector.Gemini.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Models;

namespace Koan.AI.Connector.Gemini.Tests.Specs;

/// <summary>
/// Embeddings go to <c>:batchEmbedContents</c> (not the single-input <c>:embedContent</c>), with the model resource
/// repeated in every request item and the answer's vectors kept in input order.
/// </summary>
public sealed class GeminiEmbeddingsWireSpec
{
    private const string TwoVectors = """
        { "embeddings": [ { "values": [0.25, -0.5, 1.0] }, { "values": [0.75, 0.125, -1.0] } ] }
        """;

    [Fact]
    public async Task Facade_batch_embedding_posts_batchEmbedContents_with_a_model_per_request_and_aligned_vectors()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.BatchEmbedPath, AiWireResponse.Json(TwoVectors));
        await using var host = await AiWireHost.Start(GeminiWire.HostSettings(server), ct);
        using var scope = host.Enter();

        var vectors = await Ai.EmbedBatch(["alpha", "beta"], ct);

        vectors.Should().HaveCount(2);
        vectors[0].Should().Equal(0.25f, -0.5f, 1.0f);
        vectors[1].Should().Equal(0.75f, 0.125f, -1.0f);

        var exchange = GeminiWire.Posts(server).Should().ContainSingle().Which;
        exchange.Method.Should().Be("POST");
        exchange.Path.Should().Be(GeminiWire.BatchEmbedPath);
        exchange.Query.Should().BeEmpty();
        exchange.Header(GeminiWire.ApiKeyHeader).Should().Be(GeminiWire.FakeKey);

        var requests = exchange.RequireJson().GetProperty("requests");
        requests.GetArrayLength().Should().Be(2);
        requests[0].GetProperty("model").GetString().Should().Be("models/" + GeminiWire.EmbeddingModel);
        requests[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString().Should().Be("alpha");
        requests[1].GetProperty("model").GetString().Should().Be("models/" + GeminiWire.EmbeddingModel);
        requests[1].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString().Should().Be("beta");
    }

    [Fact]
    public async Task A_models_prefixed_request_model_is_normalized_once_in_the_path_and_in_every_item()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", "/v1beta/models/text-embedding-004:batchEmbedContents", AiWireResponse.Json(TwoVectors));
        using var adapter = GeminiWire.Adapter(server, GeminiWire.NoRetry(), TimeProvider.System);

        var response = await adapter.Embed(new AiEmbeddingsRequest
        {
            Input = ["first", "second"],
            Model = "models/text-embedding-004"
        }, ct);

        response.Model.Should().Be("text-embedding-004");
        response.Dimension.Should().Be(3);
        response.Vectors.Should().HaveCount(2);
        response.Vectors[1].Should().Equal(0.75f, 0.125f, -1.0f);

        var requests = GeminiWire.Posts(server).Should().ContainSingle().Which.RequireJson().GetProperty("requests");
        requests.EnumerateArray().Select(static r => r.GetProperty("model").GetString())
            .Should().Equal("models/text-embedding-004", "models/text-embedding-004");
        server.UnmatchedExchanges.Should().BeEmpty();
    }

    [Fact]
    public async Task An_empty_input_makes_no_request()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        using var adapter = GeminiWire.Adapter(server, GeminiWire.NoRetry(), TimeProvider.System);

        var response = await adapter.Embed(new AiEmbeddingsRequest { Input = [] }, ct);

        response.Vectors.Should().BeEmpty();
        response.Dimension.Should().Be(0);
        GeminiWire.Posts(server).Should().BeEmpty();
    }
}
