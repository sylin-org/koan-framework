using System.Text.Json;
using System.Text.Json.Serialization;

namespace Koan.AI.Connector.Gemini;

/// <summary>
/// The output of the connector's two CLIs, source-generated so the adapters stay NativeAOT-clean: one line of the
/// Gemini CLI's <c>--output-format stream-json</c>, and the one document <c>agy --output-format json</c> prints.
/// </summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(GeminiCliLine))]
[JsonSerializable(typeof(AgyAnswer))]
internal sealed partial class GeminiCliJson : JsonSerializerContext
{
    /// <summary>What an <c>error</c> member says: a string, or an object's <c>message</c> with its <c>type</c> as the
    /// code, or the JSON as written; nothing when it is absent or null.</summary>
    public static (string? Code, string? Message) Fault(JsonElement? error) => error switch
    {
        { ValueKind: JsonValueKind.String } text => (null, text.GetString()),
        { ValueKind: JsonValueKind.Object } found => (Text(found, "type"), Text(found, "message") ?? found.GetRawText()),
        { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } other => (null, other.GetRawText()),
        _ => (null, null)
    };

    /// <summary>A member's text: a string as it is, any other value as its JSON; null when absent or null.</summary>
    public static string? Said(JsonElement? value) => value switch
    {
        { ValueKind: JsonValueKind.String } text => text.GetString(),
        { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } other => other.GetRawText(),
        _ => null
    };

    private static string? Text(JsonElement found, string member)
        => found.TryGetProperty(member, out var inner) && inner.ValueKind == JsonValueKind.String ? inner.GetString() : null;
}

/// <summary>
/// One line of <c>gemini --output-format stream-json</c>: <c>init</c> (its model), <c>message</c> (the assistant's
/// text, a piece when <c>delta</c> is true, else the text so far), <c>result</c> (its status, usage in <c>stats</c>,
/// and an <c>error</c> when the run failed), or <c>error</c> (a notice the run may recover from).
/// </summary>
internal sealed record GeminiCliLine(
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("role")] string? Role,
    [property: JsonPropertyName("content")] JsonElement? Content,
    [property: JsonPropertyName("delta")] bool? Delta,
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("status")] string? Status,
    [property: JsonPropertyName("response")] JsonElement? Response,
    [property: JsonPropertyName("stats")] GeminiCliStats? Stats,
    [property: JsonPropertyName("severity")] string? Severity,
    [property: JsonPropertyName("message")] JsonElement? Message,
    [property: JsonPropertyName("error")] JsonElement? Error);

/// <summary>A result's usage for the whole run.</summary>
internal sealed record GeminiCliStats(
    [property: JsonPropertyName("input_tokens")] int? InputTokens,
    [property: JsonPropertyName("output_tokens")] int? OutputTokens);

/// <summary>
/// The answer <c>agy --output-format json</c> prints: its <c>status</c> (<c>ERROR</c> when the run failed), the
/// <c>response</c> text, the <c>structured_output</c> of a run given <c>--json-schema</c>, its <c>usage</c>, and an
/// <c>error</c> when it reports one.
/// </summary>
internal sealed record AgyAnswer(
    [property: JsonPropertyName("status")] string? Status,
    [property: JsonPropertyName("response")] JsonElement? Response,
    [property: JsonPropertyName("structured_output")] JsonElement? StructuredOutput,
    [property: JsonPropertyName("usage")] AgyUsage? Usage,
    [property: JsonPropertyName("error")] JsonElement? Error);

/// <summary>The run's usage.</summary>
internal sealed record AgyUsage(
    [property: JsonPropertyName("input_tokens")] int? InputTokens,
    [property: JsonPropertyName("output_tokens")] int? OutputTokens);
