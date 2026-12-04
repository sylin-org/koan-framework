using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Catalog;
using Koan.AI.Connector.LlamaCpp;
using Koan.AI.Connector.LlamaCpp.Discovery;
using Koan.AI.Connector.LlamaCpp.Options;
using Koan.AI.Resilience;
using Koan.AI.Contracts.Models;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Koan.AI.Connector.LlamaCpp.Tests;

/// <summary>Behavioral proof of llama.cpp on the layer's OpenAI wire against the deterministic llama-server
/// wire-contract service (ARCH-0120 posture): real sockets, real SSE bytes, real status codes. The adapter is declared on
/// a bare graph, so a cell that calls it first lets its node come up (the AI layer does that on every call).</summary>
public sealed class LlamaCppAdapterWireSpecs : IClassFixture<LlamaServerWireFixture>
{
    private readonly LlamaServerWireFixture _fixture;
    private AdapterGraph _graph = null!;

    public LlamaCppAdapterWireSpecs(LlamaServerWireFixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
    }

    private OpenAiWireAdapter CreateAdapter(Action<LlamaCppOptions>? configure = null)
    {
        var options = new LlamaCppOptions
        {
            Endpoints = [_fixture.BaseUrl],
            ReadyTimeout = TimeSpan.FromSeconds(5)
        };
        configure?.Invoke(options);
        var graph = _graph = new AdapterGraph(TimeProvider.System);
        var adapter = new OpenAiWireAdapter(
            LlamaCppDialect.Row,
            OpenAiWireAdapter.Local(LlamaCppDialect.Row, options, configuration: null, new AiRetryOptions()),
            graph);
        graph.Declare(new NodeDeclaration(AiSourceSlot.NodeId(adapter.Id), "ai")
        {
            Route = adapter.Ai.Routes[0],
            Owner = adapter,
            Profile = adapter.Ai.Node
        });
        return adapter;
    }

    [Fact]
    public async Task Discovery_is_reach_a_server_that_answers_is_reachable_through_the_node_and_through_discovery()
    {
        var adapter = CreateAdapter();
        using var discovery = new LlamaCppDiscoveryAdapter(
            new ConfigurationBuilder().Build(), NullLogger<LlamaCppDiscoveryAdapter>.Instance);

        var viaDiscovery = await discovery.Probe(_fixture.BaseUrl, CancellationToken.None);
        var viaAdapter = await adapter.Probe(_fixture.BaseUrl, CancellationToken.None);
        await Node(adapter).Ready();

        viaDiscovery.Reachable.Should().BeTrue();
        viaAdapter.Reachable.Should().BeTrue();
        viaAdapter.Message.Should().Be(viaDiscovery.Message);
        Node(adapter).Status.Serves.Should().BeTrue();
    }

    [Fact]
    public async Task Discovery_is_reach_a_port_where_nothing_listens_is_unreachable_through_the_node_and_through_discovery()
    {
        const string nothing = "http://127.0.0.1:1";
        var adapter = CreateAdapter(options =>
        {
            options.Endpoints = [nothing];
            options.ReadyTimeout = TimeSpan.FromSeconds(2);
        });
        using var discovery = new LlamaCppDiscoveryAdapter(
            new ConfigurationBuilder().Build(), NullLogger<LlamaCppDiscoveryAdapter>.Instance);

        var viaDiscovery = await discovery.Probe(nothing, CancellationToken.None);
        var viaAdapter = await adapter.Probe(nothing, CancellationToken.None);
        await FluentActions.Awaiting(() => Node(adapter).Ready().AsTask()).Should().ThrowAsync<NodeNotReadyException>();

        viaDiscovery.Reason.Should().Be(AdapterReason.Unreachable);
        viaAdapter.Reason.Should().Be(viaDiscovery.Reason);
        Node(adapter).Status.Serves.Should().BeFalse();
    }

    private AdapterNode Node(OpenAiWireAdapter adapter) => _graph.Node(AiSourceSlot.NodeId(adapter.Id));

    // The adapter with its node up: the client compose bound, as every layer call finds it.
    private async Task<OpenAiWireAdapter> Ready(Action<LlamaCppOptions>? configure = null)
    {
        var adapter = CreateAdapter(configure);
        await Node(adapter).Ready();
        return adapter;
    }

    private static AiChatRequest ChatRequest(string? model = LlamaServerWireFixture.ModelId, string content = "hi") => new()
    {
        Model = model,
        Messages = [new AiMessage("user", content)]
    };

    [Fact]
    public async Task Chat_posts_openai_payload_with_bearer_auth_and_returns_completion()
    {
        var adapter = await Ready(options =>
        {
            options.DefaultModel = LlamaServerWireFixture.ModelId;
            options.ApiKey = "secret-key";
        });

        var response = await adapter.Chat(ChatRequest(content: "ping"), CancellationToken.None);

        response.Text.Should().Be("pong: ping");
        response.Model.Should().Be(LlamaServerWireFixture.ModelId);
        response.Finish.Should().Be(AiFinishReason.Stop);
        response.NativeFinish.Should().Be("stop");
        response.AdapterId.Should().Be("llamacpp");

        var request = _fixture.Requests.Single(r => r.Path == "/v1/chat/completions");
        request.Authorization.Should().Be("Bearer secret-key");
        var payload = JsonNode.Parse(request.Body)!.AsObject();
        payload["stream"]!.GetValue<bool>().Should().BeFalse();
        payload["model"]!.GetValue<string>().Should().Be(LlamaServerWireFixture.ModelId);
        payload["messages"]!.AsArray().Should().HaveCount(1);
    }

    [Fact]
    public async Task Chat_normalizes_endpoint_with_trailing_v1()
    {
        var adapter = await Ready(options =>
        {
            options.Endpoints = [_fixture.BaseUrl + "/v1"];
            options.DefaultModel = LlamaServerWireFixture.ModelId;
        });

        var response = await adapter.Chat(ChatRequest(content: "v1"), CancellationToken.None);
        response.Text.Should().Be("pong: v1");
        _fixture.Requests.Single(r => r.Path == "/v1/chat/completions").Should().NotBeNull();
    }

    [Fact]
    public async Task Chat_without_any_model_throws_correctively()
    {
        var adapter = await Ready();
        var act = () => adapter.Chat(ChatRequest(model: null), CancellationToken.None);
        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
        failure.Message.Should().Contain("Koan:Ai:LlamaCpp:DefaultModel");
        _fixture.Requests.Should().BeEmpty("a request with no model never leaves");
    }

    [Fact]
    public async Task Chat_with_unknown_model_surfaces_provider_refusal()
    {
        var adapter = await Ready(options => options.DefaultModel = LlamaServerWireFixture.ModelId);
        var act = () => adapter.Chat(ChatRequest(model: "not-loaded"), CancellationToken.None);
        (await act.Should().ThrowAsync<AdapterFailureException>()).And.Message.Should().Contain("HTTP 404");
    }

    [Fact]
    public async Task Stream_yields_deltas_in_order_until_done()
    {
        var adapter = await Ready(options => options.DefaultModel = LlamaServerWireFixture.ModelId);

        var text = new StringBuilder();
        await foreach (var chunk in adapter.Stream(ChatRequest(content: "stream"), CancellationToken.None))
        {
            chunk.AdapterId.Should().Be("llamacpp");
            chunk.Model.Should().Be(LlamaServerWireFixture.ModelId);
            text.Append(chunk.DeltaText);
        }

        text.ToString().Should().Be("Hello pong: stream");
        var request = JsonNode.Parse(_fixture.Requests.Where(r => r.Path == "/v1/chat/completions").Last().Body)!;
        request["stream"]!.GetValue<bool>().Should().BeTrue();
        request["stream_options"]!["include_usage"]!.GetValue<bool>().Should().BeTrue("the wire reports stream usage only when asked");
    }

    [Fact]
    public async Task Stream_ends_with_a_final_chunk_carrying_finish_and_usage()
    {
        var adapter = await Ready(options => options.DefaultModel = LlamaServerWireFixture.ModelId);

        var chunks = new List<AiChatChunk>();
        await foreach (var chunk in adapter.Stream(ChatRequest(content: "stream"), CancellationToken.None))
        {
            chunks.Add(chunk);
        }

        var final = chunks[^1];
        final.DeltaText.Should().BeNull();
        final.Finish.Should().Be(AiFinishReason.Stop);
        final.NativeFinish.Should().Be("stop");
        final.TokensIn.Should().Be(7);
        final.TokensOut.Should().Be(5);
        chunks.Sum(chunk => chunk.TokensOutInc ?? 0).Should().Be(5, "the increments add up to the call's output usage");
        chunks.Select(chunk => chunk.Index).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Stream_assembles_tool_call_deltas_into_complete_calls_on_the_final_chunk()
    {
        var adapter = await Ready(options => options.DefaultModel = LlamaServerWireFixture.ModelId);
        var request = ChatRequest() with
        {
            Tools = [new AiToolDefinition("lookup", "Find a city", """{"type":"object","properties":{"city":{"type":"string"}}}""")]
        };

        var chunks = new List<AiChatChunk>();
        await foreach (var chunk in adapter.Stream(request, CancellationToken.None))
        {
            chunks.Add(chunk);
        }

        chunks.Take(chunks.Count - 1).Should().OnlyContain(chunk => chunk.ToolCalls == null, "a chunk never carries a call's deltas");
        var call = chunks[^1].ToolCalls.Should().ContainSingle().Subject;
        call.Id.Should().Be("call_1");
        call.Name.Should().Be("lookup");
        call.ArgumentsJson.Should().Be("""{"city":"Lisbon"}""");
        chunks[^1].Finish.Should().Be(AiFinishReason.ToolCalls);
    }

    [Fact]
    public async Task Stream_fails_at_a_malformed_line_and_the_chunks_before_it_stand()
    {
        _fixture.InjectMalformedSseLine = true;
        try
        {
            var adapter = await Ready(options => options.DefaultModel = LlamaServerWireFixture.ModelId);
            var text = new StringBuilder();
            var act = async () =>
            {
                await foreach (var chunk in adapter.Stream(ChatRequest(), CancellationToken.None))
                {
                    text.Append(chunk.DeltaText);
                }
            };

            var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
            failure.Kind.Should().Be(AdapterFailureKind.InvalidResponse);
            failure.NodeId.Should().Be("ai:llamacpp");
            text.ToString().Should().Be("Hello", "a malformed line is never skipped, and what arrived before it stands");
        }
        finally
        {
            _fixture.InjectMalformedSseLine = false;
        }
    }

    [Fact]
    public async Task Stream_fails_at_an_error_event_inside_the_200_and_the_chunks_before_it_stand()
    {
        _fixture.InjectStreamError = true;
        try
        {
            var adapter = await Ready(options => options.DefaultModel = LlamaServerWireFixture.ModelId);
            var text = new StringBuilder();
            var act = async () =>
            {
                await foreach (var chunk in adapter.Stream(ChatRequest(), CancellationToken.None))
                {
                    text.Append(chunk.DeltaText);
                }
            };

            var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
            failure.NativeCode.Should().Be("server_overloaded");
            failure.NodeId.Should().Be("ai:llamacpp");
            text.ToString().Should().Be("Hello");
        }
        finally
        {
            _fixture.InjectStreamError = false;
        }
    }

    [Fact]
    public async Task Stream_cancellation_surfaces_operationcanceled()
    {
        var adapter = await Ready(options => options.DefaultModel = LlamaServerWireFixture.ModelId);
        using var cts = new CancellationTokenSource(0);
        var act = async () =>
        {
            await foreach (var _ in adapter.Stream(ChatRequest(), cts.Token)) { }
        };
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Embed_returns_vectors_dimension_and_records_payload()
    {
        var adapter = await Ready(options =>
        {
            options.DefaultModel = LlamaServerWireFixture.ModelId;
            options.ApiKey = "embed-key";
        });

        var response = await adapter.Embed(new AiEmbeddingsRequest
        {
            Model = LlamaServerWireFixture.ModelId,
            Input = ["one", "two"]
        }, CancellationToken.None);

        response.Vectors.Should().HaveCount(2);
        response.Dimension.Should().Be(LlamaServerWireFixture.EmbeddingDimension);
        response.TokensIn.Should().Be(LlamaServerWireFixture.EmbeddingTokens, "the server's usage.prompt_tokens is the call's input");
        response.Vectors[0].Should().Equal(LlamaServerWireFixture.EmbeddingVector(0));
        response.Vectors[1].Should().Equal(LlamaServerWireFixture.EmbeddingVector(1));

        var request = _fixture.Requests.Single(r => r.Path == "/v1/embeddings");
        request.Authorization.Should().Be("Bearer embed-key");
        var payload = JsonNode.Parse(request.Body)!.AsObject();
        payload["input"]!.AsArray().Should().HaveCount(2);
    }

    [Fact]
    public async Task Embed_without_embedding_support_fails_loudly()
    {
        _fixture.EmbeddingsDisabled = true;
        try
        {
            var adapter = await Ready(options => options.DefaultModel = LlamaServerWireFixture.ModelId);
            var act = () => adapter.Embed(new AiEmbeddingsRequest
            {
                Model = LlamaServerWireFixture.ModelId,
                Input = ["x"]
            }, CancellationToken.None);
            (await act.Should().ThrowAsync<AdapterFailureException>()).And.Message.Should().Contain("HTTP 400");
        }
        finally
        {
            _fixture.EmbeddingsDisabled = false;
        }
    }

    [Fact]
    public async Task Node_is_ready_with_default_model_listed()
    {
        var adapter = await Ready(options => options.DefaultModel = LlamaServerWireFixture.ModelId);
        await Node(adapter).Ready();
        Node(adapter).Status.State.Should().Be(NodeState.Ready);
    }

    [Fact]
    public async Task First_use_fails_with_the_reason_while_the_model_is_loading()
    {
        _fixture.HealthLoading = true;
        try
        {
            var adapter = CreateAdapter(options =>
            {
                options.DefaultModel = LlamaServerWireFixture.ModelId;
                options.ReadyTimeout = TimeSpan.FromSeconds(2);
            });
            // The node's wait is the layer's (RA13): the node names the reason, and the wire itself never waits.
            var act = () => Node(adapter).Ready().AsTask();
            var failure = await act.Should().ThrowAsync<NodeNotReadyException>();
            failure.Which.Reason.Should().Be(AdapterReason.Unreachable);
            Node(adapter).Status.State.Should().Be(NodeState.Unavailable);
            _fixture.Requests.Should().BeEmpty("nothing is sent to a server still loading its model");
        }
        finally
        {
            _fixture.HealthLoading = false;
        }
    }

    [Fact]
    public async Task ListModels_reports_the_loaded_model_with_its_limits_and_vector_length()
    {
        var adapter = await Ready(options => options.DefaultModel = LlamaServerWireFixture.ModelId);
        var models = await adapter.ListModels(CancellationToken.None);
        models.Should().ContainSingle();
        models[0].Name.Should().Be(LlamaServerWireFixture.ModelId);
        models[0].AdapterId.Should().Be("llamacpp");
        models[0].Limits.Should().NotBeNull();
        models[0].Limits!.CallsTools.Should().BeFalse("tool calling depends on llama-server's chat template");
        models[0].Limits!.Constrains.Should().BeTrue();
        models[0].Limits!.Dimension.Should().Be(LlamaServerWireFixture.EmbeddingDimension, "llama-server reports n_embd");
    }
}
