using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Koan.AI.Contracts.Models;

namespace Koan.AI.Connector.Gemini;

/// <summary>
/// The Gemini REST wire, source-generated so the adapter stays NativeAOT-clean: a <c>GenerateContentResponse</c> (also
/// one streamed event), the embeddings answer, the model list, and Google's error body. Requests are built as a
/// <see cref="JsonObject"/> so vendor options lay over them.
/// </summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(AiToolCall))]
[JsonSerializable(typeof(GeminiAnswer))]
[JsonSerializable(typeof(GeminiEmbeddings))]
[JsonSerializable(typeof(GeminiModels))]
[JsonSerializable(typeof(GeminiFault))]
[JsonSerializable(typeof(IReadOnlyList<GeminiFault>))]
internal sealed partial class GeminiJson : JsonSerializerContext;

/// <summary>The answer to <c>generateContent</c>, and one event of <c>streamGenerateContent</c>.</summary>
internal sealed record GeminiAnswer(
    [property: JsonPropertyName("candidates")] IReadOnlyList<GeminiCandidate>? Candidates,
    [property: JsonPropertyName("promptFeedback")] GeminiPromptFeedback? PromptFeedback,
    [property: JsonPropertyName("usageMetadata")] GeminiUsage? UsageMetadata,
    [property: JsonPropertyName("modelVersion")] string? ModelVersion);

/// <summary>One candidate: its content and why it stopped.</summary>
internal sealed record GeminiCandidate(
    [property: JsonPropertyName("content")] GeminiContent? Content,
    [property: JsonPropertyName("finishReason")] string? FinishReason);

/// <summary>A turn's parts.</summary>
internal sealed record GeminiContent(
    [property: JsonPropertyName("role")] string? Role,
    [property: JsonPropertyName("parts")] IReadOnlyList<GeminiPart>? Parts);

/// <summary>A part: text (a thought when <c>thought</c> is true), a function call, or inline bytes.</summary>
internal sealed record GeminiPart(
    [property: JsonPropertyName("text")] string? Text,
    [property: JsonPropertyName("thought")] bool? Thought,
    [property: JsonPropertyName("functionCall")] GeminiFunctionCall? FunctionCall,
    [property: JsonPropertyName("inlineData")] GeminiBlob? InlineData);

/// <summary>A function the model calls; <c>id</c> is present on newer models.</summary>
internal sealed record GeminiFunctionCall(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("args")] JsonElement? Args);

/// <summary>Inline bytes, base64.</summary>
internal sealed record GeminiBlob(
    [property: JsonPropertyName("mimeType")] string? MimeType,
    [property: JsonPropertyName("data")] string? Data);

/// <summary>Why the prompt itself was blocked, when it was.</summary>
internal sealed record GeminiPromptFeedback([property: JsonPropertyName("blockReason")] string? BlockReason);

/// <summary>Usage as Gemini reports it: cumulative over a stream.</summary>
internal sealed record GeminiUsage(
    [property: JsonPropertyName("promptTokenCount")] int? PromptTokenCount,
    [property: JsonPropertyName("candidatesTokenCount")] int? CandidatesTokenCount);

/// <summary>The answer to <c>batchEmbedContents</c>; <c>usageMetadata</c> where the API reports it.</summary>
internal sealed record GeminiEmbeddings(
    [property: JsonPropertyName("embeddings")] IReadOnlyList<GeminiEmbedding>? Embeddings,
    [property: JsonPropertyName("usageMetadata")] GeminiUsage? UsageMetadata);

/// <summary>One vector.</summary>
internal sealed record GeminiEmbedding([property: JsonPropertyName("values")] float[]? Values);

/// <summary>One page of <c>v1beta/models</c>.</summary>
internal sealed record GeminiModels(
    [property: JsonPropertyName("models")] IReadOnlyList<GeminiModel>? Models,
    [property: JsonPropertyName("nextPageToken")] string? NextPageToken);

/// <summary>One listed model, with the limits Gemini states for it.</summary>
internal sealed record GeminiModel(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("baseModelId")] string? BaseModelId,
    [property: JsonPropertyName("outputTokenLimit")] int? OutputTokenLimit,
    [property: JsonPropertyName("supportedGenerationMethods")] IReadOnlyList<string>? SupportedGenerationMethods);

/// <summary>Google's error body: <c>{"error":{"code","message","status","details"}}</c>.</summary>
internal sealed record GeminiFault([property: JsonPropertyName("error")] GeminiFaultBody? Error);

/// <summary>The error: its status name and details.</summary>
internal sealed record GeminiFaultBody(
    [property: JsonPropertyName("code")] int? Code,
    [property: JsonPropertyName("status")] string? Status,
    [property: JsonPropertyName("details")] IReadOnlyList<GeminiFaultDetail>? Details);

/// <summary>A detail: an <c>ErrorInfo</c> reason or a <c>RetryInfo</c> delay.</summary>
internal sealed record GeminiFaultDetail(
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("retryDelay")] string? RetryDelay);
