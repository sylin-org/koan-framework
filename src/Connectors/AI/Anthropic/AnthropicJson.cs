using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Koan.AI.Contracts.Models;

namespace Koan.AI.Connector.Anthropic;

/// <summary>
/// The Messages wire, source-generated so the adapter stays NativeAOT-clean: the answer, its blocks and usage, one
/// stream event, and the model list; and the Claude CLI's stream-json lines, whose <c>stream_event</c> carries one
/// Messages event. The request is built as a <see cref="JsonObject"/> so vendor options lay over it.
/// </summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(AiToolCall))]
[JsonSerializable(typeof(WireMessage))]
[JsonSerializable(typeof(WireEvent))]
[JsonSerializable(typeof(WireModels))]
[JsonSerializable(typeof(ClaudeLine))]
internal sealed partial class AnthropicJson : JsonSerializerContext;

/// <summary>The answer to <c>v1/messages</c> (and <c>message_start</c>'s message).</summary>
internal sealed record WireMessage(
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("content")] IReadOnlyList<WireBlock>? Content,
    [property: JsonPropertyName("stop_reason")] string? StopReason,
    [property: JsonPropertyName("usage")] WireTokens? Usage);

/// <summary>A content block: <c>text</c> or <c>tool_use</c>.</summary>
internal sealed record WireBlock(
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("text")] string? Text,
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("input")] JsonElement? Input);

/// <summary>Usage as Anthropic reports it: cumulative over a stream.</summary>
internal sealed record WireTokens(
    [property: JsonPropertyName("input_tokens")] int? InputTokens,
    [property: JsonPropertyName("output_tokens")] int? OutputTokens);

/// <summary>One server-sent event of a streamed answer.</summary>
internal sealed record WireEvent(
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("index")] int? Index,
    [property: JsonPropertyName("message")] WireMessage? Message,
    [property: JsonPropertyName("content_block")] WireBlock? ContentBlock,
    [property: JsonPropertyName("delta")] WireDelta? Delta,
    [property: JsonPropertyName("usage")] WireTokens? Usage,
    [property: JsonPropertyName("error")] WireError? Error = null);

/// <summary>An <c>error</c> event's error: Anthropic's error type and message.</summary>
internal sealed record WireError(
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("message")] string? Message);

/// <summary>What a delta event adds: text, a piece of a tool call's input, or the stop reason.</summary>
internal sealed record WireDelta(
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("text")] string? Text,
    [property: JsonPropertyName("partial_json")] string? PartialJson,
    [property: JsonPropertyName("stop_reason")] string? StopReason);

/// <summary>The answer to <c>v1/models</c>.</summary>
internal sealed record WireModels([property: JsonPropertyName("data")] IReadOnlyList<WireModel>? Data);

/// <summary>One listed model.</summary>
internal sealed record WireModel(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("display_name")] string? DisplayName);

/// <summary>
/// One line of the Claude CLI's <c>--output-format stream-json</c>: <c>system</c> (its model), <c>stream_event</c>
/// (one Messages event), <c>assistant</c> (a whole message), <c>result</c> (the answer, its usage with cache tokens and
/// the models that answered, or an error), or <c>error</c>.
/// </summary>
internal sealed record ClaudeLine(
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("subtype")] string? Subtype,
    [property: JsonPropertyName("is_error")] bool? IsError,
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("event")] WireEvent? Event,
    [property: JsonPropertyName("message")] WireMessage? Message,
    [property: JsonPropertyName("result")] JsonElement? Result,
    [property: JsonPropertyName("structured_output")] JsonElement? StructuredOutput,
    [property: JsonPropertyName("usage")] ClaudeUsage? Usage,
    [property: JsonPropertyName("modelUsage")] IReadOnlyDictionary<string, JsonElement>? ModelUsage,
    [property: JsonPropertyName("error")] JsonElement? Error);

/// <summary>A result's usage: input counts the prompt-cache writes and reads with the uncached tokens.</summary>
internal sealed record ClaudeUsage(
    [property: JsonPropertyName("input_tokens")] int? InputTokens,
    [property: JsonPropertyName("cache_creation_input_tokens")] int? CacheCreationInputTokens,
    [property: JsonPropertyName("cache_read_input_tokens")] int? CacheReadInputTokens,
    [property: JsonPropertyName("output_tokens")] int? OutputTokens);
