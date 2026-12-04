using System.Text.Json.Nodes;
using Koan.Testing.Integration;

namespace Koan.AI.Connectors.Testing.OpenAiWire;

/// <summary>
/// The AI family's conformance class on the layer's OpenAI chat-completions wire: it answers each <see cref="AiCase"/>
/// in the chat-completions wire under the provider's prefix. A provider's class names its node and its section; a local
/// server is placed by <c>{section}:Endpoints</c> with its optional key at <c>{section}:ApiKey</c>, and a cloud
/// provider overrides <see cref="Configure"/> to set its base. It inherits core's specs and the family's capability
/// specs.
/// </summary>
public abstract class OpenAiWireConformance : AiConformance
{
    /// <summary>The provider's configuration section (<c>Koan:Ai:LMStudio</c>).</summary>
    protected abstract string Section { get; }

    /// <summary>The source the switchboard names (<c>lmstudio</c>).</summary>
    protected abstract string Provider { get; }

    /// <summary>The route the node's probe asks, when it is not the model listing; answered 200.</summary>
    protected virtual string? ProbePath => null;

    /// <summary>The prefix the provider's routes live under on the wire server.</summary>
    protected virtual string Prefix => "/v1";

    /// <summary>Whether the provider documents a model listing; one that documents none is asked for none.</summary>
    protected virtual bool ListsModels => true;

    /// <inheritdoc />
    protected override string Node => $"ai:{Provider}";

    /// <inheritdoc />
    protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSetting($"{Section}:Endpoints:0", $"http://127.0.0.1:{port}")
            .WithSetting($"{Section}:ApiKey", credential)
            .WithSetting("Koan:Providers:Ai", Provider);

    /// <inheritdoc />
    protected override void Answer(AiWireServer server, AiCase scenario)
    {
        if (scenario == AiCase.Models)
        {
            if (!ListsModels) return;
            var models = Prefix + "/models";
            var data = new JsonArray();
            foreach (var id in Models) data.Add(new JsonObject { ["id"] = id, ["object"] = "model", ["owned_by"] = "organization_owner" });
            var listing = new JsonObject { ["object"] = "list", ["data"] = data }.ToJsonString();
            server.Handle(e => e.Method == "GET" && e.Path == models, _ => AiWireResponse.Json(listing));
            if (ProbePath is { } probe)
                server.Handle(e => e.Method == "GET" && e.Path == probe, _ => AiWireResponse.Json("""{"status":"ok"}"""));
            return;
        }

        var completions = Prefix + "/chat/completions";
        server.Handle(e => e.Method == "POST" && e.Path == completions, _ => scenario switch
        {
            AiCase.Chat => AiWireResponse.Json(Completion(Message(ChatText), "stop")),
            AiCase.Typed => AiWireResponse.Json(Completion(Message(TypedJson), "stop")),
            AiCase.ToolCall => AiWireResponse.Json(Completion(
                new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = null,
                    ["tool_calls"] = new JsonArray(new JsonObject
                    {
                        ["id"] = "call_wire_1",
                        ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = ToolName, ["arguments"] = ToolArguments }
                    })
                },
                "tool_calls")),
            // A strict schema the model declines answers in `refusal`, under an ordinary finish.
            AiCase.Refused => AiWireResponse.Json(Completion(
                new JsonObject { ["role"] = "assistant", ["content"] = null, ["refusal"] = "I can't help with that." },
                "stop")),
            AiCase.Truncated => AiWireResponse.Json(Completion(Message("{\"summary\":\"fi"), "length")),
            AiCase.Unparseable => AiWireResponse.Json(Completion(Message("This is not JSON."), "stop")),
            AiCase.StreamText => AiWireResponse.Sse(AiWireSse.OpenAi(
                Chunk(new JsonObject { ["role"] = "assistant", ["content"] = "" }),
                Chunk(new JsonObject { ["content"] = StreamDeltas[0] }),
                Chunk(new JsonObject { ["content"] = StreamDeltas[1] }),
                Chunk(new JsonObject(), "stop"),
                Usage())),
            AiCase.StreamToolCall => AiWireResponse.Sse(AiWireSse.OpenAi(
                Chunk(new JsonObject { ["role"] = "assistant", ["content"] = "" }),
                Chunk(new JsonObject { ["content"] = StreamDeltas[0] }),
                Chunk(CallDelta(new JsonObject
                {
                    ["index"] = 0,
                    ["id"] = "call_wire_1",
                    ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = ToolName, ["arguments"] = "{\"city\":\"Sea" }
                })),
                Chunk(CallDelta(new JsonObject
                {
                    ["index"] = 0,
                    ["function"] = new JsonObject { ["arguments"] = "ttle\"}" }
                })),
                Chunk(new JsonObject(), "tool_calls"),
                Usage())),
            // A stream that fails ends at its error event: no [DONE].
            AiCase.StreamError => AiWireResponse.Sse(AiWireSse.OpenAiWithoutDone(
                Chunk(new JsonObject { ["role"] = "assistant", ["content"] = "" }),
                Chunk(new JsonObject { ["content"] = StreamDeltas[0] }),
                """{"error":{"message":"The server is overloaded, retry later.","type":"server_error","param":null,"code":"server_overloaded"}}""")),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null)
        });
    }

    private static JsonObject Message(string text) => new() { ["role"] = "assistant", ["content"] = text };

    private static string Completion(JsonObject message, string finish) => new JsonObject
    {
        ["id"] = "chatcmpl-wire-1",
        ["object"] = "chat.completion",
        ["created"] = 1764331200,
        ["model"] = ChatModel,
        ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["message"] = message, ["finish_reason"] = finish }),
        ["usage"] = new JsonObject { ["prompt_tokens"] = TokensIn, ["completion_tokens"] = TokensOut, ["total_tokens"] = TokensIn + TokensOut }
    }.ToJsonString();

    private static JsonObject CallDelta(JsonObject call) => new() { ["tool_calls"] = new JsonArray(call) };

    private static string Chunk(JsonObject delta, string? finish = null) => new JsonObject
    {
        ["id"] = "chatcmpl-wire-s",
        ["object"] = "chat.completion.chunk",
        ["created"] = 1764331200,
        ["model"] = ChatModel,
        ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta, ["finish_reason"] = finish })
    }.ToJsonString();

    // The usage chunk a stream sends last when the request asked for it (stream_options.include_usage): no choices.
    private static string Usage() => new JsonObject
    {
        ["id"] = "chatcmpl-wire-s",
        ["object"] = "chat.completion.chunk",
        ["created"] = 1764331200,
        ["model"] = ChatModel,
        ["choices"] = new JsonArray(),
        ["usage"] = new JsonObject { ["prompt_tokens"] = TokensIn, ["completion_tokens"] = TokensOut, ["total_tokens"] = TokensIn + TokensOut }
    }.ToJsonString();
}
