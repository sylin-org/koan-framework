using System.Text.Json.Nodes;
using Koan.AI.Connectors.Testing;
using Koan.Testing.Integration;

namespace Koan.AI.Connector.Gemini.Tests;

/// <summary>
/// The AI family's conformance class on the Gemini REST API: the adapter is pointed at a loopback port by its configured
/// base URL and given its key, and answers each <see cref="AiCase"/> in Gemini's own wire. It inherits core's specs and
/// the family's capability specs. Gemini has no refusal finish (it blocks), so the refused cell is not asked of it.
/// </summary>
public sealed class GeminiConformance : AiConformance
{
    private const string Generate = "/v1beta/models/" + ChatModel + ":generateContent";
    private const string Stream = "/v1beta/models/" + ChatModel + ":streamGenerateContent";

    /// <inheritdoc />
    protected override string Node => "ai:gemini";

    /// <inheritdoc />
    protected override IReadOnlyList<string> CredentialEnvironment => ["GEMINI_API_KEY", "GOOGLE_API_KEY"];

    /// <inheritdoc />
    protected override bool Refuses => false;

    /// <inheritdoc />
    protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSetting("Koan:Ai:Gemini:BaseUrl", $"http://127.0.0.1:{port}")
            .WithSetting("Koan:Ai:Gemini:ApiKey", credential)
            .WithSetting("Koan:Providers:Ai", "gemini")
            // The machine's real gemini and agy CLIs must not join the topology.
            .WithSetting("Koan:Ai:GeminiCli:Executable", "koan-conformance-no-such-gemini")
            .WithSetting("Koan:Ai:Agy:Executable", "koan-conformance-no-such-agy");

    /// <inheritdoc />
    protected override void Answer(AiWireServer server, AiCase scenario)
    {
        if (scenario == AiCase.Models)
        {
            var models = new JsonArray();
            foreach (var id in Models)
            {
                models.Add(new JsonObject
                {
                    ["name"] = "models/" + id,
                    ["outputTokenLimit"] = 8192,
                    ["supportedGenerationMethods"] = new JsonArray("generateContent", "countTokens")
                });
            }

            var listing = new JsonObject { ["models"] = models }.ToJsonString();
            server.Handle(static e => e.Method == "GET" && e.Path == "/v1beta/models", _ => AiWireResponse.Json(listing));
            return;
        }

        var streams = scenario is AiCase.StreamText or AiCase.StreamToolCall or AiCase.StreamError;
        server.Handle(e => e.Method == "POST" && e.Path == (streams ? Stream : Generate), _ => scenario switch
        {
            AiCase.Chat => AiWireResponse.Json(Answer(Text(ChatText), "STOP", TokensOut)),
            AiCase.Typed => AiWireResponse.Json(Answer(Text(TypedJson), "STOP", TokensOut)),
            AiCase.ToolCall => AiWireResponse.Json(Answer(Call(), "STOP", TokensOut)),
            AiCase.Truncated => AiWireResponse.Json(Answer(Text("{\"summary\":\"fi"), "MAX_TOKENS", TokensOut)),
            AiCase.Unparseable => AiWireResponse.Json(Answer(Text("This is not JSON."), "STOP", TokensOut)),
            // Gemini reports usage as the running total; the final event carries the call's.
            AiCase.StreamText => AiWireResponse.Sse(AiWireSse.Gemini(
                Answer(Text(StreamDeltas[0]), null, 3),
                Answer(Text(StreamDeltas[1]), "STOP", TokensOut))),
            // Gemini sends a function call whole, in one part.
            AiCase.StreamToolCall => AiWireResponse.Sse(AiWireSse.Gemini(
                Answer(Text(StreamDeltas[0]), null, 3),
                Answer(Call(), "STOP", TokensOut))),
            AiCase.StreamError => AiWireResponse.Sse(AiWireSse.Gemini(
                Answer(Text(StreamDeltas[0]), null, 3),
                new JsonObject
                {
                    ["error"] = new JsonObject { ["code"] = 503, ["status"] = "UNAVAILABLE", ["message"] = "The model is overloaded." }
                }.ToJsonString())),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null)
        });
    }

    private static JsonObject Text(string text) => new() { ["text"] = text };

    private static JsonObject Call() => new()
    {
        ["functionCall"] = new JsonObject { ["id"] = "call_wire_1", ["name"] = ToolName, ["args"] = JsonNode.Parse(ToolArguments) }
    };

    private static string Answer(JsonObject part, string? finish, int tokensOut)
    {
        var candidate = new JsonObject { ["content"] = new JsonObject { ["role"] = "model", ["parts"] = new JsonArray(part) } };
        if (finish is not null) candidate["finishReason"] = finish;
        return new JsonObject
        {
            ["candidates"] = new JsonArray(candidate),
            ["usageMetadata"] = new JsonObject { ["promptTokenCount"] = TokensIn, ["candidatesTokenCount"] = tokensOut },
            ["modelVersion"] = ChatModel
        }.ToJsonString();
    }
}
