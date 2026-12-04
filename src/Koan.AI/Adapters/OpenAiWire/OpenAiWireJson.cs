using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Koan.AI.Contracts.Models;

namespace Koan.AI.Adapters.OpenAiWire;

/// <summary>
/// The chat-completions wire, source-generated so the wire stays NativeAOT-clean: a completion and a stream chunk (one
/// shape), the embeddings request and answer, and the model list. The chat request is built as a
/// <see cref="JsonObject"/> so vendor options lay over it.
/// </summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(AiToolCall))]
[JsonSerializable(typeof(OpenAiCompletion))]
[JsonSerializable(typeof(OpenAiEmbeddingsRequest))]
[JsonSerializable(typeof(OpenAiEmbeddings))]
[JsonSerializable(typeof(OpenAiModels))]
internal sealed partial class OpenAiWireJson : JsonSerializerContext;

/// <summary>A <c>chat.completion</c>, or one <c>chat.completion.chunk</c> of a stream (its choices carry a delta).</summary>
internal sealed record OpenAiCompletion(
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("choices")] IReadOnlyList<OpenAiChoice>? Choices,
    [property: JsonPropertyName("usage")] OpenAiUsage? Usage);

/// <summary>One choice: the whole message, or the delta of a stream chunk, and why it finished.</summary>
internal sealed record OpenAiChoice(
    [property: JsonPropertyName("message")] OpenAiMessage? Message,
    [property: JsonPropertyName("delta")] OpenAiMessage? Delta,
    [property: JsonPropertyName("finish_reason")] string? FinishReason);

/// <summary>An assistant message or delta: its text, its tool calls, and the model's refusal of a strict schema.</summary>
internal sealed record OpenAiMessage(
    [property: JsonPropertyName("content")] string? Content,
    [property: JsonPropertyName("tool_calls")] IReadOnlyList<OpenAiToolCall>? ToolCalls,
    [property: JsonPropertyName("refusal")] string? Refusal = null);

/// <summary>A tool call, whole or (in a stream) a piece at <see cref="Index"/>.</summary>
internal sealed record OpenAiToolCall(
    [property: JsonPropertyName("index")] int? Index,
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("function")] OpenAiFunction? Function);

/// <summary>A call's function: its name, and its arguments as a JSON string (whole or a fragment) or, from some
/// servers, the object itself.</summary>
internal sealed record OpenAiFunction(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("arguments")] JsonElement? Arguments);

/// <summary>Usage: the prompt and completion tokens of the call.</summary>
internal sealed record OpenAiUsage(
    [property: JsonPropertyName("prompt_tokens")] int? PromptTokens,
    [property: JsonPropertyName("completion_tokens")] int? CompletionTokens);

/// <summary>The <c>embeddings</c> request.</summary>
internal sealed record OpenAiEmbeddingsRequest(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("input")] IReadOnlyList<string> Input);

/// <summary>The <c>embeddings</c> answer: one vector per input, and the input tokens when the server reports them.</summary>
internal sealed record OpenAiEmbeddings(
    [property: JsonPropertyName("model")] string? Model,
    [property: JsonPropertyName("data")] IReadOnlyList<OpenAiEmbedding>? Data,
    [property: JsonPropertyName("usage")] OpenAiUsage? Usage);

/// <summary>One vector, at its input's index.</summary>
internal sealed record OpenAiEmbedding(
    [property: JsonPropertyName("index")] int Index,
    [property: JsonPropertyName("embedding")] float[]? Embedding);

/// <summary>The <c>models</c> answer.</summary>
internal sealed record OpenAiModels([property: JsonPropertyName("data")] IReadOnlyList<OpenAiModel>? Data);

/// <summary>One listed model, with what llama-server reports of it in <c>meta</c>.</summary>
internal sealed record OpenAiModel(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("owned_by")] string? OwnedBy,
    [property: JsonPropertyName("meta")] OpenAiModelMeta? Meta);

/// <summary>llama-server's model facts: <c>n_embd</c> is the length of the vectors the model embeds to.</summary>
internal sealed record OpenAiModelMeta([property: JsonPropertyName("n_embd")] int? Embedding);
