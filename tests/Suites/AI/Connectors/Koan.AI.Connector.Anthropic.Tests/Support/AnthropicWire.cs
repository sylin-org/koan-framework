using Koan.AI.Connector.Anthropic.Options;
using Koan.AI.Connectors.Testing;
using Koan.AI.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.AI.Connector.Anthropic.Tests.Support;

/// <summary>Literals and builders shared by the Anthropic wire cells. Every key here is an obviously fake literal.</summary>
internal static class AnthropicWire
{
    public const string FakeKey = "sk-ant-test-not-a-real-key-0001";
    public const string FakeEnvKey = "sk-ant-test-not-a-real-env-key-0002";
    public const string ApiKeyVariable = "ANTHROPIC_API_KEY";
    public const string MessagesPath = "/v1/messages";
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

    /// <summary>
    /// The adapter over the real retrying client the module builds (retry handler over SocketsHttpHandler), pointed at
    /// <paramref name="server"/> and waiting through <paramref name="clock"/>.
    /// </summary>
    public static AnthropicAdapter Adapter(
        AiWireServer server,
        RecordingTimeProvider clock,
        AiRetryOptions retry,
        AnthropicOptions? options = null,
        ILogger<AnthropicAdapter>? logger = null)
    {
        var resolved = options ?? new AnthropicOptions { ApiKey = FakeKey, DefaultModel = Model };
        resolved.BaseUrl = server.BaseUrl;
        var http = AiHttpClientFactory.Create(retry, clock, TimeSpan.FromSeconds(30), server.BaseUri);
        return new AnthropicAdapter(http, logger ?? NullLogger<AnthropicAdapter>.Instance, resolved, retry, clock);
    }

    /// <summary>Configuration for a real AddKoan() host whose Anthropic Cloud provider points at <paramref name="server"/>.</summary>
    public static Dictionary<string, string?> HostSettings(AiWireServer server, string? apiKey)
    {
        var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Koan:Ai:Anthropic:BaseUrl"] = server.BaseUrl,
            ["Koan:Ai:Anthropic:DefaultModel"] = Model,
            // Keep the local Claude CLI out of the topology so only the Cloud HTTP source can answer.
            ["Koan:Ai:Anthropic:Transport"] = "cloud"
        };

        if (apiKey is not null)
        {
            settings["Koan:Ai:Anthropic:ApiKey"] = apiKey;
        }

        return settings;
    }

    /// <summary>The Messages requests the server saw, ignoring anything else (for example background health probes).</summary>
    public static IReadOnlyList<AiWireExchange> MessagesRequests(AiWireServer server)
        => server.Exchanges.Where(static exchange => exchange.Path == MessagesPath).ToArray();
}
