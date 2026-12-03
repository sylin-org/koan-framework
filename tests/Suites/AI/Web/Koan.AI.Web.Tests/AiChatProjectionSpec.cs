using System.Net;
using AwesomeAssertions;
using Koan.AI.Contracts.Models;
using Koan.AI.Web.Tests.Support;
using Xunit;

namespace Koan.AI.Web.Tests;

/// <summary>
/// <c>POST /ai/chat</c> and <c>POST /ai/embeddings</c> through the real projection: JSON binding, the AI pipeline's
/// routing (source hint, priority election, model defaulting, member connection string), the adapter call, and the
/// serialized response.
/// </summary>
public sealed class AiChatProjectionSpec
{
    [Fact]
    public async Task Chat_binds_the_request_routes_it_to_the_hinted_source_and_serializes_the_adapter_answer()
    {
        var alpha = new StubAiAdapter("alpha-ai")
        {
            OnChat = (request, _) => Task.FromResult(new AiChatResponse
            {
                Text = "Hi there.",
                Finish = AiFinishReason.Stop,
                NativeFinish = "end_turn",
                TokensIn = 11,
                TokensOut = 3,
                Model = "alpha-chat-2026-01",
                // The pipeline, not the adapter, owns the adapter id the response reports.
                AdapterId = "spoofed-by-adapter"
            })
        };
        var beta = new StubAiAdapter("beta-ai");
        await using var host = await AiWebTestHost.Start(AiWebTestHost.Test, alpha, beta);
        host.AddSource(AiWebTestSources.Create("alpha", "alpha-ai", 60, AiWebTestSources.Chat));
        host.AddSource(AiWebTestSources.Create("beta", "beta-ai", 70, AiWebTestSources.Chat));
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        const string body = """
            {
              "messages": [
                { "role": "system", "content": "You are terse." },
                { "role": "user", "content": "Say hi", "name": "leo" }
              ],
              "model": "alpha-chat-large",
              "options": {
                "temperature": 0.25,
                "maxOutputTokens": 48,
                "topP": 0.9,
                "stop": ["END"],
                "seed": 7,
                "responseFormat": "json",
                "top_k": 5
              },
              "route": { "source": "alpha" }
            }
            """;
        using var response = await client.SendAsync(AiWebWire.Post("/ai/chat", body), ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");

        beta.ChatRequests.Should().BeEmpty("the route hint names alpha although beta has the higher priority");
        var received = alpha.ChatRequests.Should().ContainSingle().Subject;
        received.Messages.Select(m => (m.Role, m.Content)).Should().Equal(("system", "You are terse."), ("user", "Say hi"));
        received.Messages[1].Name.Should().Be("leo");
        received.Model.Should().Be("alpha-chat-large", "an explicit request model wins over the source default");
        received.InternalConnectionString.Should().Be(AiWebTestSources.MemberUrl("alpha"));
        received.Route!.Source.Should().Be("alpha");
        var options = received.Options!;
        options.Temperature.Should().Be(0.25);
        options.MaxOutputTokens.Should().Be(48);
        options.TopP.Should().Be(0.9);
        options.Stop.Should().Equal("END");
        options.Seed.Should().Be(7);
        options.ResponseFormat.Should().Be("json");
        options.VendorOptions.Should().NotBeNull();
        options.VendorOptions!["top_k"].GetInt32().Should().Be(5, "unknown option fields pass through as vendor options");

        var json = await AiWebWire.ReadJson(response, ct);
        json.GetProperty("text").GetString().Should().Be("Hi there.");
        json.GetProperty("finish").GetString().Should().Be("Stop");
        json.GetProperty("nativeFinish").GetString().Should().Be("end_turn");
        json.GetProperty("model").GetString().Should().Be("alpha-chat-2026-01");
        json.GetProperty("adapterId").GetString().Should().Be("alpha-ai");
        json.GetProperty("tokensIn").GetInt32().Should().Be(11);
        json.GetProperty("tokensOut").GetInt32().Should().Be(3);
        json.TryGetProperty("toolCalls", out _).Should().BeFalse("a response without tool calls omits the member");
    }

    [Fact]
    public async Task Chat_without_hint_or_model_elects_the_highest_priority_source_and_its_configured_model()
    {
        var alpha = new StubAiAdapter("alpha-ai");
        var beta = new StubAiAdapter("beta-ai");
        await using var host = await AiWebTestHost.Start(AiWebTestHost.Test, alpha, beta);
        host.AddSource(AiWebTestSources.Create("alpha", "alpha-ai", 60, AiWebTestSources.Chat));
        host.AddSource(AiWebTestSources.Create("beta", "beta-ai", 70, AiWebTestSources.Chat));
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        using var response = await client.SendAsync(
            AiWebWire.Post("/ai/chat", """{ "messages": [ { "role": "user", "content": "hello" } ] }"""),
            ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        alpha.ChatRequests.Should().BeEmpty();
        var received = beta.ChatRequests.Should().ContainSingle().Subject;
        received.Model.Should().Be(AiWebTestSources.ModelFor("beta", AiWebTestSources.Chat));
        received.InternalConnectionString.Should().Be(AiWebTestSources.MemberUrl("beta"));

        var json = await AiWebWire.ReadJson(response, ct);
        json.GetProperty("text").GetString().Should().Be("ok");
        json.GetProperty("adapterId").GetString().Should().Be("beta-ai");
        json.GetProperty("model").GetString().Should().Be(AiWebTestSources.ModelFor("beta", AiWebTestSources.Chat));
    }

    [Fact]
    public async Task Embeddings_bind_the_inputs_route_to_the_embedding_source_and_return_every_vector_in_order()
    {
        var alpha = new StubAiAdapter("alpha-ai")
        {
            OnEmbed = (_, _) => Task.FromResult(new AiEmbeddingsResponse
            {
                Vectors = [[0.25f, -0.5f, 1f], [0f, 0.125f, -1f]],
                Model = "alpha-embedding-v2",
                Dimension = 3
            })
        };
        var beta = new StubAiAdapter("beta-ai");
        await using var host = await AiWebTestHost.Start(AiWebTestHost.Test, alpha, beta);
        host.AddSource(AiWebTestSources.Create("alpha", "alpha-ai", 60, AiWebTestSources.Embedding));
        host.AddSource(AiWebTestSources.Create("beta", "beta-ai", 70, AiWebTestSources.Chat));
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        using var response = await client.SendAsync(
            AiWebWire.Post("/ai/embeddings", """{ "input": ["first", "second"], "model": "alpha-embedding" }"""),
            ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        beta.EmbedRequests.Should().BeEmpty("beta publishes no Embedding capability");
        var received = alpha.EmbedRequests.Should().ContainSingle().Subject;
        received.Input.Should().Equal("first", "second");
        received.Model.Should().Be("alpha-embedding");
        received.InternalConnectionString.Should().Be(AiWebTestSources.MemberUrl("alpha"));

        var json = await AiWebWire.ReadJson(response, ct);
        json.GetProperty("model").GetString().Should().Be("alpha-embedding-v2");
        json.GetProperty("dimension").GetInt32().Should().Be(3);
        var vectors = json.GetProperty("vectors").EnumerateArray()
            .Select(vector => vector.EnumerateArray().Select(value => value.GetSingle()).ToArray())
            .ToArray();
        vectors.Should().HaveCount(2);
        vectors[0].Should().Equal(0.25f, -0.5f, 1f);
        vectors[1].Should().Equal(0f, 0.125f, -1f);
    }
}
