using System.Text.Json.Nodes;
using Koan.AI.Connectors.Testing;
using Koan.Testing.Integration;

namespace Koan.AI.Connector.Anthropic.Tests;

/// <summary>
/// The AI family's conformance class on the Anthropic Messages API: the adapter is pointed at a loopback port by its
/// configured base URL and given its key, and answers each <see cref="AiCase"/> in Anthropic's own wire. It inherits
/// core's specs and the family's capability specs.
/// </summary>
public sealed class AnthropicConformance : AiConformance
{
    private const string Messages = "/v1/messages";

    /// <inheritdoc />
    protected override string Node => "ai:anthropic";

    /// <inheritdoc />
    protected override IReadOnlyList<string> CredentialEnvironment => ["ANTHROPIC_API_KEY"];

    /// <inheritdoc />
    protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSetting("Koan:Ai:Anthropic:BaseUrl", $"http://127.0.0.1:{port}")
            .WithSetting("Koan:Ai:Anthropic:ApiKey", credential)
            .WithSetting("Koan:Providers:Ai", "anthropic")
            // The machine's real claude CLI must not join the topology.
            .WithSetting("Koan:Ai:AnthropicCli:Executable", "koan-conformance-no-such-claude");

    /// <inheritdoc />
    protected override void Answer(AiWireServer server, AiCase scenario)
    {
        if (scenario == AiCase.Models)
        {
            var data = new JsonArray();
            foreach (var id in Models) data.Add(new JsonObject { ["type"] = "model", ["id"] = id, ["display_name"] = id });
            var listing = new JsonObject { ["data"] = data, ["has_more"] = false }.ToJsonString();
            server.Handle(static e => e.Method == "GET" && e.Path == "/v1/models", _ => AiWireResponse.Json(listing));
            return;
        }

        server.Handle(static e => e.Method == "POST" && e.Path == Messages, _ => scenario switch
        {
            AiCase.Chat => AiWireResponse.Json(Message(Text(ChatText), "end_turn")),
            AiCase.Typed => AiWireResponse.Json(Message(Text(TypedJson), "end_turn")),
            AiCase.ToolCall => AiWireResponse.Json(Message(
                new JsonObject
                {
                    ["type"] = "tool_use",
                    ["id"] = "toolu_wire_1",
                    ["name"] = ToolName,
                    ["input"] = JsonNode.Parse(ToolArguments)
                },
                "tool_use")),
            AiCase.Refused => AiWireResponse.Json(Message(Text(""), "refusal")),
            AiCase.Truncated => AiWireResponse.Json(Message(Text("{\"summary\":\"fi"), "max_tokens")),
            AiCase.Unparseable => AiWireResponse.Json(Message(Text("This is not JSON."), "end_turn")),
            AiCase.StreamText => AiWireResponse.Sse(Stream(TextDelta(StreamDeltas[0]), TextDelta(StreamDeltas[1]), Stop("end_turn"))),
            AiCase.StreamToolCall => AiWireResponse.Sse(Stream(
                TextDelta(StreamDeltas[0]),
                ("content_block_start", new JsonObject
                {
                    ["type"] = "content_block_start",
                    ["index"] = 1,
                    ["content_block"] = new JsonObject
                    {
                        ["type"] = "tool_use",
                        ["id"] = "toolu_wire_1",
                        ["name"] = ToolName,
                        ["input"] = new JsonObject()
                    }
                }),
                ("content_block_delta", new JsonObject
                {
                    ["type"] = "content_block_delta",
                    ["index"] = 1,
                    ["delta"] = new JsonObject { ["type"] = "input_json_delta", ["partial_json"] = "{\"city\":\"Sea" }
                }),
                ("content_block_delta", new JsonObject
                {
                    ["type"] = "content_block_delta",
                    ["index"] = 1,
                    ["delta"] = new JsonObject { ["type"] = "input_json_delta", ["partial_json"] = "ttle\"}" }
                }),
                ("content_block_stop", new JsonObject { ["type"] = "content_block_stop", ["index"] = 1 }),
                Stop("tool_use"))),
            AiCase.StreamError => AiWireResponse.Sse(Stream(
                TextDelta(StreamDeltas[0]),
                ("error", new JsonObject
                {
                    ["type"] = "error",
                    ["error"] = new JsonObject { ["type"] = "overloaded_error", ["message"] = "Overloaded" }
                }))),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null)
        });
    }

    private static JsonObject Text(string text) => new() { ["type"] = "text", ["text"] = text };

    private static string Message(JsonObject block, string stop) => new JsonObject
    {
        ["id"] = "msg_wire_1",
        ["type"] = "message",
        ["role"] = "assistant",
        ["model"] = ChatModel,
        ["content"] = new JsonArray(block),
        ["stop_reason"] = stop,
        ["stop_sequence"] = null,
        ["usage"] = new JsonObject { ["input_tokens"] = TokensIn, ["output_tokens"] = TokensOut }
    }.ToJsonString();

    private static JsonObject Start() => new()
    {
        ["type"] = "message_start",
        ["message"] = new JsonObject
        {
            ["id"] = "msg_wire_1",
            ["type"] = "message",
            ["role"] = "assistant",
            ["model"] = ChatModel,
            ["content"] = new JsonArray(),
            ["stop_reason"] = null,
            ["usage"] = new JsonObject { ["input_tokens"] = TokensIn, ["output_tokens"] = 1 }
        }
    };

    private static JsonObject OpenText() => new()
    {
        ["type"] = "content_block_start",
        ["index"] = 0,
        ["content_block"] = new JsonObject { ["type"] = "text", ["text"] = "" }
    };

    private static (string, JsonObject) TextDelta(string text) => ("content_block_delta", new JsonObject
    {
        ["type"] = "content_block_delta",
        ["index"] = 0,
        ["delta"] = new JsonObject { ["type"] = "text_delta", ["text"] = text }
    });

    private static (string, JsonObject) Stop(string reason) => ("message_delta", new JsonObject
    {
        ["type"] = "message_delta",
        ["delta"] = new JsonObject { ["stop_reason"] = reason, ["stop_sequence"] = null },
        ["usage"] = new JsonObject { ["output_tokens"] = TokensOut }
    });

    // message_start, the first text block opened, the given events, then message_stop (none after an error event).
    private static IReadOnlyList<string> Stream(params (string Name, JsonObject Data)[] events)
    {
        var all = new List<(string, string)> { ("message_start", Start().ToJsonString()), ("content_block_start", OpenText().ToJsonString()) };
        all.AddRange(events.Select(static e => (e.Name, e.Data.ToJsonString())));
        // A stream that fails ends at its error event.
        if (events[^1].Name != "error") all.Add(("message_stop", new JsonObject { ["type"] = "message_stop" }.ToJsonString()));
        return AiWireSse.Anthropic(all.ToArray());
    }
}
