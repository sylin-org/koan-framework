using Koan.AI.Connectors.Testing;

namespace Koan.AI.Connector.Anthropic.Tests.Support;

/// <summary>Literals and builders shared by the Anthropic wire cells. Every key here is an obviously fake literal.</summary>
internal static class AnthropicWire
{
    public const string FakeKey = "sk-ant-test-not-a-real-key-0001";
    public const string FakeEnvKey = "sk-ant-test-not-a-real-env-key-0002";
    public const string ApiKeyVariable = "ANTHROPIC_API_KEY";
    public const string MessagesPath = "/v1/messages";
    public const string ModelsPath = "/v1/models";
    public const string Post = "POST";
    public const string ApiVersion = "2023-06-01";
    public const string Model = "claude-wire-test-model";

    /// <summary>The instant the recording clock reports.</summary>
    public static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A non-streaming Messages answer with one text block.</summary>
    public static string TextMessage(string text, int inputTokens, int outputTokens) =>
        $$$"""
        {
          "id": "msg_wire_1",
          "type": "message",
          "role": "assistant",
          "model": "{{{Model}}}",
          "content": [ { "type": "text", "text": "{{{text}}}" } ],
          "stop_reason": "end_turn",
          "stop_sequence": null,
          "usage": { "input_tokens": {{{inputTokens}}}, "output_tokens": {{{outputTokens}}} }
        }
        """;

    /// <summary>An Anthropic error body (<c>{type:"error",error:{type,message}}</c>).</summary>
    public static string Error(string type, string message) =>
        $$$"""{"type":"error","error":{"type":"{{{type}}}","message":"{{{message}}}"}}""";

    /// <summary>Configuration for a real AddKoan() host whose Anthropic Cloud provider points at <paramref name="server"/>.</summary>
    public static Dictionary<string, string?> HostSettings(AiWireServer server, string? apiKey)
    {
        var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Koan:Ai:Anthropic:BaseUrl"] = server.BaseUrl,
            ["Koan:Ai:Anthropic:DefaultModel"] = Model,
            // The switchboard names the Cloud HTTP source, so the local Claude CLI cannot answer.
            ["Koan:Providers:Ai"] = "anthropic"
        };

        if (apiKey is not null)
        {
            settings["Koan:Ai:Anthropic:ApiKey"] = apiKey;
        }

        return settings;
    }

    /// <summary>The Messages requests the server saw, ignoring anything else (the node's model-listing probe).</summary>
    public static IReadOnlyList<AiWireExchange> MessagesRequests(AiWireServer server)
        => server.Exchanges.Where(static exchange => exchange.Path == MessagesPath).ToArray();

    /// <summary>The one Messages request the server saw.</summary>
    public static AiWireExchange SingleMessages(AiWireServer server)
        => MessagesRequests(server).Should().ContainSingle().Which;
}
