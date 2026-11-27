namespace Koan.AI.Contracts;

/// <summary>
/// Normalizes friendly AI verb aliases (for example <c>"Understand"</c>, <c>"Agent"</c>,
/// <c>"ImageGen"</c>, <c>"Judge"</c>, or <c>"Embed"</c>) to canonical capability keys.
/// </summary>
public static class AiCapabilityAliases
{
    /// <summary>
    /// Normalizes a verb or capability alias to its canonical capability identifier.
    /// </summary>
    public static string Normalize(string verb)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(verb);

        return verb.Trim().ToLowerInvariant() switch
        {
            "chat" or "stream" or "streaming" => AiCapability.Chat,
            "understand" or "jsonschema" or "structured" or "structuredschema" => AiCapability.JsonSchema,
            "tools" or "agent" or "toolcalling" => AiCapability.Tools,
            "embed" or "embedding" or "embeddings" => "Embedding",
            "judge" or "verify" or "evaluate" => AiCapability.Evaluate,
            "rerank" => AiCapability.Rerank,
            "imagine" or "image" or "imagegen" or "imagegenerate" or "render" => AiCapability.Imagine,
            "edit" or "imageedit" => AiCapability.Edit,
            "speak" or "speech" or "tts" => AiCapability.Speak,
            "transcribe" or "stt" => AiCapability.Transcribe,
            "vision" => AiCapability.Vision,
            _ => verb.Trim()
        };
    }

    internal static string[] ExpandAliases(string capability)
    {
        if (string.IsNullOrWhiteSpace(capability))
        {
            return [];
        }

        var trimmed = capability.Trim();
        var normalized = Normalize(trimmed);

        if (trimmed.Equals("Streaming", StringComparison.OrdinalIgnoreCase))
        {
            return [AiCapability.Streaming];
        }

        if (trimmed.Equals("Stream", StringComparison.OrdinalIgnoreCase))
        {
            return [AiCapability.Streaming, AiCapability.Chat];
        }

        return normalized switch
        {
            AiCapability.Chat => [AiCapability.Chat, AiCapability.Streaming],
            "Embedding" => ["Embedding", AiCapability.Embed],
            _ when !string.Equals(trimmed, normalized, StringComparison.OrdinalIgnoreCase) => [normalized, trimmed],
            _ => [normalized]
        };
    }
}
