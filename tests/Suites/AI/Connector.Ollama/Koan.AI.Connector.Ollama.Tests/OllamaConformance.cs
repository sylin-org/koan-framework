using System.Text.Json.Nodes;
using Koan.AI.Connectors.Testing;
using Koan.Testing.Integration;

namespace Koan.AI.Connector.Ollama.Tests;

/// <summary>
/// The AI family's conformance class on Ollama's native API: the adapter is pointed at a loopback port by its configured
/// endpoint, with the scripted chat model as its default so the provision step has nothing to pull, and answers each
/// <see cref="AiCase"/> in Ollama's own wire (<c>api/chat</c>, NDJSON lines, <c>api/tags</c>). Ollama takes no key, so
/// the credential is ignored. It inherits core's specs (Ollama's probe included: the R21 row's home) and the family's
/// capability specs.
/// </summary>
public sealed class OllamaConformance : AiConformance
{
    /// <inheritdoc />
    protected override string Node => "ai:ollama";

    /// <inheritdoc />
    protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSetting("Koan:Ai:Ollama:Endpoints:0", $"http://127.0.0.1:{port}")
            .WithSetting("Koan:Ai:Ollama:DefaultModel", ChatModel)
            .WithSetting("Koan:Providers:Ai", "ollama");

    /// <summary>Ollama reports no refusal: a model that declines answers in text, finishing <c>stop</c>.</summary>
    protected override bool Refuses => false;

    /// <inheritdoc />
    protected override void Answer(AiWireServer server, AiCase scenario)
    {
        if (scenario == AiCase.Models)
        {
            var models = new JsonArray();
            foreach (var name in Models) models.Add(new JsonObject { ["name"] = name, ["model"] = name });
            var listing = new JsonObject { ["models"] = models }.ToJsonString();
            server.Handle(static e => e.Method == "GET" && e.Path == "/api/tags", _ => AiWireResponse.Json(listing));
            return;
        }

        server.Handle(static e => e.Method == "POST" && e.Path == "/api/chat", _ => scenario switch
        {
            AiCase.Chat => AiWireResponse.Json(Line(ChatText, done: "stop")),
            AiCase.Typed => AiWireResponse.Json(Line(TypedJson, done: "stop")),
            AiCase.ToolCall => AiWireResponse.Json(Line("", done: "stop", call: true)),
            AiCase.Truncated => AiWireResponse.Json(Line("{\"summary\":\"fi", done: "length")),
            AiCase.Unparseable => AiWireResponse.Json(Line("This is not JSON.", done: "stop")),
            AiCase.StreamText => Lines(Line(StreamDeltas[0]), Line(StreamDeltas[1]), Line("", done: "stop")),
            AiCase.StreamToolCall => Lines(Line(StreamDeltas[0]), Line("", call: true), Line("", done: "stop")),
            AiCase.StreamError => Lines(Line(StreamDeltas[0]), """{"error":"llama runner process has terminated"}"""),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null)
        });
    }

    /// <summary>One line of Ollama's chat answer: the assistant's text, a complete tool call when asked, and on the last
    /// line <c>done</c> with its reason and the counts.</summary>
    internal static string Line(string content, string? done = null, bool call = false)
    {
        var message = new JsonObject { ["role"] = "assistant", ["content"] = content };
        if (call)
        {
            message["tool_calls"] = new JsonArray(new JsonObject
            {
                ["id"] = "call_wire_1",
                ["function"] = new JsonObject { ["name"] = ToolName, ["arguments"] = JsonNode.Parse(ToolArguments) }
            });
        }

        var line = new JsonObject { ["model"] = ChatModel, ["message"] = message, ["done"] = done is not null };
        if (done is null) return line.ToJsonString();
        line["done_reason"] = done;
        line["prompt_eval_count"] = TokensIn;
        line["eval_count"] = TokensOut;
        return line.ToJsonString();
    }

    /// <summary>A streamed answer: one JSON document per line.</summary>
    internal static AiWireResponse Lines(params string[] lines)
        => AiWireResponse.Text(200, string.Join("\n", lines) + "\n", "application/x-ndjson");
}
