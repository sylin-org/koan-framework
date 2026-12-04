using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Koan.AI.Contracts.Models;

namespace Koan.AI.Connector.Ollama;

/// <summary>
/// Ollama's native wire, source-generated so the adapter stays NativeAOT-clean: the chat answer and each NDJSON line of
/// a streamed one, the embedding answer, the installed-model listing, and the pull answer. Requests are built as a
/// <see cref="JsonObject"/> so vendor options lay over them.
/// </summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(AiToolCall))]
[JsonSerializable(typeof(WireChat))]
[JsonSerializable(typeof(WireEmbed))]
[JsonSerializable(typeof(WireTags))]
[JsonSerializable(typeof(WireStatus))]
internal sealed partial class OllamaJson : JsonSerializerContext;

/// <summary>The answer to <c>api/chat</c>, and each line of a streamed one; the last carries <c>done</c>, the reason and
/// the counts.</summary>
internal sealed record WireChat(
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("message")] WireMessage? Message,
    [property: JsonPropertyName("done")] bool Done,
    [property: JsonPropertyName("done_reason")] string? DoneReason,
    [property: JsonPropertyName("prompt_eval_count")] int? PromptEvalCount,
    [property: JsonPropertyName("eval_count")] int? EvalCount);

/// <summary>The assistant's message: its text and any tool calls.</summary>
internal sealed record WireMessage(
    [property: JsonPropertyName("content")] string? Content,
    [property: JsonPropertyName("tool_calls")] IReadOnlyList<WireToolCall>? ToolCalls);

/// <summary>A tool call, complete: Ollama never sends one in fragments.</summary>
internal sealed record WireToolCall(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("function")] WireFunction? Function);

/// <summary>The function a tool call names; its arguments are an object, or a JSON string on older servers.</summary>
internal sealed record WireFunction(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("arguments")] JsonElement? Arguments);

/// <summary>The answer to <c>api/embed</c>: one vector per input, and the input tokens counted.</summary>
internal sealed record WireEmbed(
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("embeddings")] IReadOnlyList<float[]>? Embeddings,
    [property: JsonPropertyName("prompt_eval_count")] int? PromptEvalCount);

/// <summary>The answer to <c>api/tags</c>: the installed models.</summary>
internal sealed record WireTags([property: JsonPropertyName("models")] IReadOnlyList<WireTag>? Models);

/// <summary>One installed model.</summary>
internal sealed record WireTag(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("model")] string? Model);

/// <summary>The answer to <c>api/pull</c> when it does not stream: its status, or the error that stopped it.</summary>
internal sealed record WireStatus(
    [property: JsonPropertyName("status")] string? Status,
    [property: JsonPropertyName("error")] string? Error);
