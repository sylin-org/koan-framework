using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Koan.AI.Connector.OpenAI;

/// <summary>
/// OpenAI's image and audio answers, source-generated so the adapter stays NativeAOT-clean. The chat, embeddings and
/// model answers are the wire's; requests are built as a <see cref="JsonObject"/> so vendor options lay over them.
/// </summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(OpenAiImages))]
[JsonSerializable(typeof(OpenAiTranscript))]
internal sealed partial class OpenAiJson : JsonSerializerContext;

/// <summary>The answer of <c>images/generations</c> and <c>images/edits</c>.</summary>
internal sealed record OpenAiImages([property: JsonPropertyName("data")] IReadOnlyList<OpenAiImage>? Data);

/// <summary>One image: its bytes as base64 (<c>gpt-image</c>, or <c>dall-e</c> when asked), else a signed link.</summary>
internal sealed record OpenAiImage(
    [property: JsonPropertyName("b64_json")] string? Base64,
    [property: JsonPropertyName("url")] string? Url,
    [property: JsonPropertyName("revised_prompt")] string? RevisedPrompt);

/// <summary>The answer of <c>audio/transcriptions</c>; <c>verbose_json</c> adds the language, duration and segments.</summary>
internal sealed record OpenAiTranscript(
    [property: JsonPropertyName("text")] string? Text,
    [property: JsonPropertyName("language")] string? Language,
    [property: JsonPropertyName("duration")] double? Duration,
    [property: JsonPropertyName("segments")] IReadOnlyList<OpenAiTranscriptSegment>? Segments);

/// <summary>One timed segment of a transcript, in seconds.</summary>
internal sealed record OpenAiTranscriptSegment(
    [property: JsonPropertyName("text")] string? Text,
    [property: JsonPropertyName("start")] double Start,
    [property: JsonPropertyName("end")] double End);
