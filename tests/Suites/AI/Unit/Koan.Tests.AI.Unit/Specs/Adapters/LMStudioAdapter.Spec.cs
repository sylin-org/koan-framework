using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Connector.LMStudio;
using Koan.AI.Connector.LMStudio.Options;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Sources;
using Koan.AI.Resilience;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Koan.Tests.AI.Unit.Specs.Adapters;

public class LMStudioAdapterSpec
{
    [Fact]
    public async Task ChatAsync_serializes_payload_and_attaches_auth()
    {
        var handler = new RecordingHandler((request, ct) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/models")
            {
                return JsonResponse("{\"data\":[{\"id\":\"phi3:mini\"}]}");
            }

            if (path == "/v1/chat/completions")
            {
                var response = new JsonObject
                {
                    ["id"] = "chat-1",
                    ["model"] = "phi3:mini",
                    ["choices"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["index"] = 0,
                            ["message"] = new JsonObject
                            {
                                ["role"] = "assistant",
                                ["content"] = "Done"
                            },
                            ["finish_reason"] = "stop"
                        }
                    }
                };

                return JsonResponse(response.ToJsonString());
            }

            throw new InvalidOperationException($"Unexpected request path '{path}'");
        });

        var adapter = CreateAdapter(handler, new LMStudioOptions
        {
            Endpoints = ["http://localhost:1234"],
            DefaultModel = "phi3:mini",
            ApiKey = "secret"
        });

        await adapter.Node.Ready();

        var response = await adapter.Chat(new AiChatRequest
        {
            Messages = new List<AiMessage>
            {
                new("user", "Ping")
            }
        });

        response.Text.Should().Be("Done");
        response.Model.Should().Be("phi3:mini");
        response.AdapterId.Should().Be("lmstudio");

        var chatRequest = handler.Requests.Single(r => r.Uri.AbsolutePath == "/v1/chat/completions");
        chatRequest.Authorization.Should().Be("Bearer secret");

        var payload = JsonNode.Parse(chatRequest.Body!)!.AsObject();
        payload["model"]!.GetValue<string>().Should().Be("phi3:mini");
        payload["stream"]!.GetValue<bool>().Should().BeFalse();
        payload["messages"]!.AsArray().Should().HaveCount(1);
    }

    [Fact]
    public async Task StreamAsync_yields_chunks_from_sse_payload()
    {
        var handler = new RecordingHandler((request, ct) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/models")
            {
                return JsonResponse("{\"data\":[{\"id\":\"phi3:mini\"}]}");
            }

            if (path == "/v1/chat/completions")
            {
                var streamPayload = "data: {\"id\":\"chunk-1\",\"model\":\"phi3:mini\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"Hel\"}}]}\n\n" +
                                    "data: {\"id\":\"chunk-2\",\"model\":\"phi3:mini\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"lo\"}}]}\n\n" +
                                    "data: [DONE]\n\n";

                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(streamPayload, Encoding.UTF8)
                };

                response.Content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
                return response;
            }

            throw new InvalidOperationException($"Unexpected request path '{path}'");
        });

        var adapter = CreateAdapter(handler);

        var chunks = new List<AiChatChunk>();
        await foreach (var chunk in adapter.Stream(new AiChatRequest
        {
            Messages = new List<AiMessage> { new("user", "Hello?") }
        }))
        {
            chunks.Add(chunk);
        }

        chunks.Should().HaveCount(2);
        chunks.Select(c => c.DeltaText).Should().BeEquivalentTo(new[] { "Hel", "lo" }, options => options.WithStrictOrdering());
        chunks.Select(c => c.Model).Distinct().Should().Equal("phi3:mini");

        handler.Requests.Should().Contain(r => r.Uri.AbsolutePath == "/v1/models");
    }

    [Fact]
    public async Task EmbedAsync_maps_inputs_and_returns_vectors()
    {
        var handler = new RecordingHandler((request, ct) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/models")
            {
                return JsonResponse("{\"data\":[{\"id\":\"phi3:mini\"}]}");
            }

            if (path == "/v1/embeddings")
            {
                var response = new JsonObject
                {
                    ["model"] = "nomic-embed",
                    ["data"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["index"] = 0,
                            ["embedding"] = new JsonArray(1.0, 0.0, 0.5)
                        },
                        new JsonObject
                        {
                            ["index"] = 1,
                            ["embedding"] = new JsonArray(0.1, 0.2, 0.3)
                        }
                    }
                };

                return JsonResponse(response.ToJsonString());
            }

            throw new InvalidOperationException($"Unexpected request path '{path}'");
        });

        var adapter = CreateAdapter(handler);
        await adapter.Node.Ready();

        var response = await adapter.Embed(new AiEmbeddingsRequest
        {
            Model = "nomic-embed",
            Input = new List<string> { "a", "b" }
        });

        response.Model.Should().Be("nomic-embed");
        response.Vectors.Should().HaveCount(2);
        response.Dimension.Should().Be(3);

        var embedRequest = handler.Requests.Single(r => r.Uri.AbsolutePath == "/v1/embeddings");
        var payload = JsonNode.Parse(embedRequest.Body!)!.AsObject();
        payload["input"]!.AsArray().Should().HaveCount(2);
    }

    [Fact]
    public async Task First_use_marks_the_node_degraded_when_the_default_model_is_missing()
    {
        var handler = new RecordingHandler((request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath == "/v1/models")
            {
                return JsonResponse("{\"data\":[{\"id\":\"phi3:mini\"}]}");
            }

            throw new InvalidOperationException("Readiness should only query /v1/models");
        });

        var adapter = CreateAdapter(handler, new LMStudioOptions
        {
            Endpoints = ["http://localhost:1234"],
            DefaultModel = "missing-model"
        });

        await adapter.Node.Ready();

        adapter.Node.Status.State.Should().Be(NodeState.Degraded);
        adapter.Node.Status.Serves.Should().BeTrue();
    }

    [Fact]
    public async Task Inspection_uses_the_candidate_openai_models_protocol()
    {
        var handler = new RecordingHandler((request, _) =>
        {
            request.RequestUri!.AbsolutePath.Should().Be("/v1/models");
            return JsonResponse("""{"data":[{"id":"local-model","owned_by":"local"}]}""");
        });
        using var adapter = CreateAdapter(handler);

        var result = await adapter.Inspect(new AiSourceCandidate
        {
            Provider = "lmstudio",
            Endpoint = "http://localhost:1234"
        });

        result.Available.Should().BeTrue();
        result.Models.Should().Equal("local-model");
        result.Capabilities.Should().Contain("Chat");
    }

    private static LMStudioAdapter CreateAdapter(RecordingHandler handler, LMStudioOptions? options = null)
    {
        var effectiveOptions = options ?? new LMStudioOptions
        {
            Endpoints = ["http://localhost:1234"],
            DefaultModel = "phi3:mini"
        };
        effectiveOptions.ReadyTimeout = TimeSpan.FromSeconds(1);

        // The client the module builds, over the recording handler in place of the socket.
        var built = OpenAiCompatibleAdapterBase.CreateHttp(
            LMStudioAdapter.Profile, effectiveOptions, new AiRetryOptions(), TimeProvider.System);
        OpenAiCompatibleAdapterBase.Credential(LMStudioAdapter.Profile, effectiveOptions)
            .TryResolve(null, out var key, out _);
        var http = AdapterHttp.Create(built.Profile, built.Route, key, TimeProvider.System, handler);
        built.Dispose();

        return new LMStudioAdapter(http, NullLogger<LMStudioAdapter>.Instance, new AdapterGraph(TimeProvider.System),
            effectiveOptions);
    }

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode statusCode = HttpStatusCode.OK)
    {
        return new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> _responder;

        public RecordingHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        public List<RecordedRequest> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            var authorization = request.Headers.Authorization?.ToString();
            Requests.Add(new RecordedRequest(request.Method, request.RequestUri!, body, authorization));

            return _responder(request, cancellationToken);
        }
    }

    private sealed record RecordedRequest(HttpMethod Method, Uri Uri, string? Body, string? Authorization);
}

