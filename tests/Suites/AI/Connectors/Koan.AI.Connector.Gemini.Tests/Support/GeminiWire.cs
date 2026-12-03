using Koan.AI.Connector.Gemini.Options;
using Koan.AI.Connectors.Testing;
using Koan.AI.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.AI.Connector.Gemini.Tests.Support;

/// <summary>
/// Gemini wire vocabulary for the hermetic cells: the fake key, the real REST paths the adapter must call, canned
/// <c>GenerateContentResponse</c> bodies, Google error bodies, and the two ways a cell reaches the wire server (a
/// directly constructed adapter, or an <c>AddKoan()</c> host configured through <c>Koan:Ai:Gemini:BaseUrl</c>).
/// </summary>
internal static class GeminiWire
{
    /// <summary>An obviously fake key. Hermetic cells always configure it so a machine-level GEMINI_API_KEY never leaks in.</summary>
    public const string FakeKey = "gemini-test-not-a-real-key-0001";

    public const string ApiKeyHeader = "x-goog-api-key";
    public const string ChatModel = "gemini-2.5-flash";
    public const string EmbeddingModel = "gemini-embedding-001";
    public const string GenerateContentPath = "/v1beta/models/gemini-2.5-flash:generateContent";
    public const string StreamGenerateContentPath = "/v1beta/models/gemini-2.5-flash:streamGenerateContent";
    public const string StreamQuery = "?alt=sse";
    public const string BatchEmbedPath = "/v1beta/models/gemini-embedding-001:batchEmbedContents";

    public const string GeminiKeyVariable = "GEMINI_API_KEY";
    public const string GoogleKeyVariable = "GOOGLE_API_KEY";

    /// <summary>A one-candidate text answer with usage and a model version.</summary>
    public static string TextResponse(string text, int promptTokens, int candidateTokens, string modelVersion = "gemini-2.5-flash-001")
        => $$"""
            {
              "candidates": [
                { "content": { "role": "model", "parts": [ { "text": {{Quote(text)}} } ] }, "finishReason": "STOP", "index": 0 }
              ],
              "usageMetadata": { "promptTokenCount": {{promptTokens}}, "candidatesTokenCount": {{candidateTokens}}, "totalTokenCount": {{promptTokens + candidateTokens}} },
              "modelVersion": "{{modelVersion}}"
            }
            """;

    /// <summary>A Google API error body: <c>{"error":{"code","message","status","details"}}</c>.</summary>
    public static string GoogleError(int code, string status, string message, string? reason = null, string? retryDelay = null)
    {
        var details = new List<string>();
        if (reason is not null)
        {
            details.Add($$"""{ "@type": "type.googleapis.com/google.rpc.ErrorInfo", "reason": "{{reason}}", "domain": "googleapis.com" }""");
        }

        if (retryDelay is not null)
        {
            details.Add($$"""{ "@type": "type.googleapis.com/google.rpc.RetryInfo", "retryDelay": "{{retryDelay}}" }""");
        }

        var detailJson = details.Count == 0 ? string.Empty : $$""", "details": [ {{string.Join(", ", details)}} ]""";
        return $$"""{ "error": { "code": {{code}}, "message": {{Quote(message)}}, "status": "{{status}}"{{detailJson}} } }""";
    }

    /// <summary>The model-listing route the host's startup validation reads.</summary>
    public const string ModelsPath = "/v1beta/models";

    /// <summary>The model requests the server saw, ignoring the host's startup read of the model listing.</summary>
    public static IReadOnlyList<AiWireExchange> Posts(AiWireServer server)
        => server.Exchanges.Where(static exchange => exchange.Method == "POST").ToArray();

    /// <summary>Hermetic host settings: the fake key, the wire server as BaseUrl, and the switchboard naming the cloud
    /// source (no CLI answers). The server also answers the model listing the host reads once at startup, with the
    /// default models.</summary>
    public static Dictionary<string, string?> HostSettings(AiWireServer server, string? apiKey = FakeKey)
    {
        server.Handle(
            static exchange => exchange.Method == "GET" && exchange.Path == ModelsPath,
            static _ => AiWireResponse.Json(
                "{\"models\":[{\"name\":\"models/gemini-2.5-flash\"},{\"name\":\"models/gemini-embedding-001\"},{\"name\":\"models/gemini-2.5-flash-image\"}]}"));
        var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Koan:Ai:Gemini:BaseUrl"] = server.BaseUrl,
            ["Koan:Providers:Ai"] = "gemini"
        };

        if (apiKey is not null)
        {
            settings["Koan:Ai:Gemini:ApiKey"] = apiKey;
        }

        return settings;
    }

    /// <summary>A directly constructed adapter whose client is the production AdapterHttp pointed at the wire server.</summary>
    public static GeminiAdapter Adapter(
        AiWireServer server,
        AiRetryOptions retry,
        TimeProvider timeProvider,
        ILogger<GeminiAdapter>? logger = null)
    {
        var options = new GeminiOptions { ApiKey = FakeKey, BaseUrl = server.BaseUrl };
        return new(
            GeminiAdapter.CreateHttp(options, retry, timeProvider),
            logger ?? NullLogger<GeminiAdapter>.Instance,
            options);
    }

    /// <summary>A retry policy that sends every request exactly once.</summary>
    public static AiRetryOptions NoRetry() => new() { Enabled = false };

    private static string Quote(string value) => System.Text.Json.JsonSerializer.Serialize(value);
}
