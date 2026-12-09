using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Koan.AI.Connector.LlamaCpp.Tests;

/// <summary>Deterministic llama-server wire-contract service (ARCH-0120 posture): a real Kestrel
/// host speaking llama-server's documented OpenAI-compatible REST contract. HuggingFace is
/// download-gated in the proof environment, so no real GGUF can be fetched; this proves the full
/// wire path (sockets, SSE bytes, status codes, recorded requests) — model-inference behavior is
/// out of scope by nature and reported as such.</summary>
public sealed class LlamaServerWireFixture : IAsyncLifetime
{
    public const string ModelId = "test-gguf";
    public const int EmbeddingDimension = 8;

    /// <summary>The input tokens every embeddings answer reports in <c>usage.prompt_tokens</c>.</summary>
    public const int EmbeddingTokens = 3;

    private WebApplication? _app;
    private readonly List<RecordedRequest> _requests = [];

    public IReadOnlyList<RecordedRequest> Requests => _requests;
    public string BaseUrl { get; private set; } = string.Empty;

    /// <summary>Simulates llama-server still loading the model: <c>GET /health</c> answers 503.</summary>
    public bool HealthLoading { get; set; }

    /// <summary>Simulates a server started without <c>--embedding</c>: embeddings answer 400.</summary>
    public bool EmbeddingsDisabled { get; set; }

    /// <summary>Injects one malformed SSE line before the first good chunk.</summary>
    public bool InjectMalformedSseLine { get; set; }

    /// <summary>Sends an <c>error</c> payload inside the 200 stream after the first delta.</summary>
    public bool InjectStreamError { get; set; }

    public string? ServerApiKey { get; set; }

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        // Port 0: the socket owns its port from the bind, so suites running side by side never race for one.
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();

        app.MapGet("/health", () => HealthLoading
            ? Results.Json(new { error = new { message = "loading model" } }, statusCode: 503)
            : Results.Json(new { status = "ok" }));

        app.MapGet("/v1/models", () => Results.Json(new
        {
            @object = "list",
            // llama-server reports the loaded model's facts in meta; n_embd is its vector length.
            data = new[] { new { id = ModelId, @object = "model", owned_by = "llama.cpp", meta = new { n_embd = EmbeddingDimension } } }
        }));

        app.MapPost("/v1/chat/completions", async (HttpContext context) =>
        {
            var body = await new StreamReader(context.Request.Body, Encoding.UTF8).ReadToEndAsync(context.RequestAborted);
            var payload = JsonNode.Parse(body)!.AsObject();
            _requests.Add(new RecordedRequest(
                context.Request.Path,
                body,
                context.Request.Headers.Authorization.ToString()));

            var requestedModel = payload["model"]?.GetValue<string>();
            if (requestedModel is not null && !string.Equals(requestedModel, ModelId, StringComparison.OrdinalIgnoreCase))
            {
                return Results.Json(new
                {
                    error = new { message = $"model '{requestedModel}' not found", type = "invalid_request_error" }
                }, statusCode: 404);
            }

            var lastUser = payload["messages"]?.AsArray().LastOrDefault(m => m?["role"]?.GetValue<string>() == "user")?["content"]?.GetValue<string>() ?? "";
            if (payload["stream"]?.GetValue<bool>() == true)
            {
                context.Response.StatusCode = (int)HttpStatusCode.OK;
                context.Response.ContentType = "text/event-stream";
                async Task Send(JsonObject delta, string? finish = null, JsonObject? usage = null)
                {
                    var frame = new JsonObject
                    {
                        ["id"] = "chatcmpl-1",
                        ["object"] = "chat.completion.chunk",
                        ["model"] = ModelId,
                        ["choices"] = usage is null
                            ? new JsonArray { new JsonObject { ["index"] = 0, ["delta"] = delta, ["finish_reason"] = finish } }
                            : new JsonArray()
                    };
                    if (usage is not null)
                    {
                        frame["usage"] = usage;
                    }

                    await context.Response.WriteAsync($"data: {frame.ToJsonString()}\n\n", context.RequestAborted);
                }

                var first = true;
                foreach (var delta in new[] { "Hello", " ", "pong:", " ", lastUser })
                {
                    await Send(new JsonObject { ["content"] = delta });
                    if (first && InjectMalformedSseLine)
                    {
                        await context.Response.WriteAsync("data: {not-json}\n\n", context.RequestAborted);
                    }

                    if (first && InjectStreamError)
                    {
                        await context.Response.WriteAsync(
                            "data: {\"error\":{\"message\":\"server busy\",\"type\":\"server_error\",\"code\":\"server_overloaded\"}}\n\n",
                            context.RequestAborted);
                    }

                    first = false;
                }

                var hasTools = payload["tools"] is JsonArray { Count: > 0 };
                if (hasTools)
                {
                    // The wire sends a call in pieces: id and name first, then the arguments in fragments.
                    await Send(new JsonObject
                    {
                        ["tool_calls"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["index"] = 0, ["id"] = "call_1", ["type"] = "function",
                                ["function"] = new JsonObject { ["name"] = "lookup", ["arguments"] = "{\"city\":" }
                            }
                        }
                    });
                    await Send(new JsonObject
                    {
                        ["tool_calls"] = new JsonArray
                        {
                            new JsonObject { ["index"] = 0, ["function"] = new JsonObject { ["arguments"] = "\"Lisbon\"}" } }
                        }
                    });
                }

                await Send(new JsonObject(), hasTools ? "tool_calls" : "stop");
                if (payload["stream_options"]?["include_usage"]?.GetValue<bool>() == true)
                {
                    await Send(new JsonObject(), usage: new JsonObject { ["prompt_tokens"] = 7, ["completion_tokens"] = 5, ["total_tokens"] = 12 });
                }

                await context.Response.WriteAsync("data: [DONE]\n\n", context.RequestAborted);
                return Results.Empty;
            }

            var completion = new JsonObject
            {
                ["id"] = "chatcmpl-1",
                ["object"] = "chat.completion",
                ["created"] = 1_900_000_000L,
                ["model"] = ModelId,
                ["choices"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["index"] = 0,
                        ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = $"pong: {lastUser}" },
                        ["finish_reason"] = "stop"
                    }
                },
                ["usage"] = new JsonObject { ["prompt_tokens"] = 1, ["completion_tokens"] = 1, ["total_tokens"] = 2 }
            };
            return Results.Text(completion.ToJsonString(), "application/json");
        });

        app.MapPost("/v1/embeddings", async (HttpContext context) =>
        {
            var body = await new StreamReader(context.Request.Body, Encoding.UTF8).ReadToEndAsync(context.RequestAborted);
            var payload = JsonNode.Parse(body)!.AsObject();
            _requests.Add(new RecordedRequest(
                context.Request.Path,
                body,
                context.Request.Headers.Authorization.ToString()));

            if (EmbeddingsDisabled)
            {
                return Results.Json(new
                {
                    error = new { message = "this server was started without --embedding and cannot serve embeddings" }
                }, statusCode: 400);
            }

            var input = payload["input"] as JsonArray ?? new JsonArray();
            var embedding = new JsonObject
            {
                ["object"] = "list",
                ["model"] = ModelId,
                ["data"] = new JsonArray(input.Select((_, index) => (JsonNode)new JsonObject
                {
                    ["object"] = "embedding",
                    ["index"] = index,
                    ["embedding"] = new JsonArray(EmbeddingVector(index).Select(v => (JsonNode)JsonValue.Create(v)!).ToArray())
                }).ToArray()),
                ["usage"] = new JsonObject { ["prompt_tokens"] = EmbeddingTokens, ["total_tokens"] = EmbeddingTokens }
            };
            return Results.Text(embedding.ToJsonString(), "application/json");
        });

        _app = app;
        await app.StartAsync();
        BaseUrl = (app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault()
            ?? throw new InvalidOperationException("The llama-server wire fixture did not report its bound address.")).TrimEnd('/');
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            try { await _app.StopAsync(); } catch { }
            await _app.DisposeAsync();
        }
    }

    public static float[] EmbeddingVector(int index) => Enumerable
        .Range(0, EmbeddingDimension)
        .Select(dimension => (float)Math.Sin(index + 1 + dimension))
        .ToArray();

    public void Reset() => _requests.Clear();
}

public sealed record RecordedRequest(string Path, string Body, string Authorization);
