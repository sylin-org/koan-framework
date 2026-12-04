using System.Text.Json;
using System.Text.Json.Serialization;

namespace Koan.AI.Connector.OpenAI;

/// <summary>The Codex CLI's <c>codex exec --json</c> lines, source-generated so the adapter stays NativeAOT-clean.</summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(CodexLine))]
internal sealed partial class CodexJson : JsonSerializerContext;

/// <summary>
/// One line of <c>codex exec --json</c>: <c>thread.started</c> (its thread id), <c>item.delta</c> or
/// <c>agent_message_delta</c> (a piece of the answer), <c>item.completed</c> or <c>agent_message</c> (a whole agent
/// message), <c>turn.completed</c> (the usage), <c>turn.failed</c> or <c>error</c> (a message or an error object).
/// </summary>
internal sealed record CodexLine(
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("thread_id")] string? ThreadId,
    [property: JsonPropertyName("delta")] JsonElement? Delta,
    [property: JsonPropertyName("text")] string? Text,
    [property: JsonPropertyName("item")] CodexItem? Item,
    [property: JsonPropertyName("usage")] CodexUsage? Usage,
    [property: JsonPropertyName("message")] JsonElement? Message,
    [property: JsonPropertyName("error")] JsonElement? Error);

/// <summary>A completed item; an <c>agent_message</c> carries its text whole or in content parts.</summary>
internal sealed record CodexItem(
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("text")] string? Text,
    [property: JsonPropertyName("content")] IReadOnlyList<CodexPart>? Content);

/// <summary>One content part of an agent message.</summary>
internal sealed record CodexPart([property: JsonPropertyName("text")] string? Text);

/// <summary>The turn's usage.</summary>
internal sealed record CodexUsage(
    [property: JsonPropertyName("input_tokens")] int? InputTokens,
    [property: JsonPropertyName("output_tokens")] int? OutputTokens);
