using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Koan.AI.Contracts.Models;
using Microsoft.Extensions.AI;

namespace Koan.AI.Pipeline;

internal static class ChatResponseMapper
{
    private const string AdapterIdKey = "koan:ai:adapter-id";

    // ChatFinishReason holds one string, so Koan's word and the provider's own ride beside it and win on the way back:
    // a refusal or a vendor string survives the bridge unchanged.
    private const string FinishKey = "koan:ai:finish";
    private const string NativeFinishKey = "koan:ai:native-finish";

    // A chunk's tail (complete tool calls, finish, usage, the output increment) rides whole beside the update, so the
    // final chunk crosses the bridge as the adapter built it (Ai§3 Stream parity); the text is the update's.
    private const string ChunkKey = "koan:ai:chunk";

    public static AiChatResponse ToAiChatResponse(ChatResponse response)
    {
        var toolCalls = response.Messages
            .SelectMany(m => m.Contents)
            .OfType<FunctionCallContent>()
            .Select(c => new AiToolCall
            {
                Name = c.Name,
                ArgumentsJson = c.Arguments is null ? "{}" : JsonSerializer.Serialize(c.Arguments),
                Id = c.CallId
            })
            .ToList();

        string? adapterId = null;
        if (response.AdditionalProperties is not null &&
            response.AdditionalProperties.TryGetValue(AdapterIdKey, out var rawAdapterId))
        {
            var candidate = rawAdapterId?.ToString();
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                adapterId = candidate;
            }
        }

        adapterId ??= response.ResponseId;

        AiFinishReason? finish = null;
        string? nativeFinish = null;
        if (response.AdditionalProperties is { } properties)
        {
            if (properties.TryGetValue(FinishKey, out var rawFinish) && rawFinish is AiFinishReason carried)
            {
                finish = carried;
            }

            if (properties.TryGetValue(NativeFinishKey, out var rawNative) && rawNative is string carriedNative)
            {
                nativeFinish = carriedNative;
            }
        }

        return new AiChatResponse
        {
            Text = response.Text,
            Finish = finish ?? FinishOf(response.FinishReason),
            NativeFinish = nativeFinish ?? response.FinishReason?.Value,
            TokensIn = (int?)(response.Usage?.InputTokenCount),
            TokensOut = (int?)(response.Usage?.OutputTokenCount),
            Model = response.ModelId,
            AdapterId = adapterId,
            ToolCalls = toolCalls.Count > 0 ? toolCalls : null,
        };
    }

    public static ChatResponse FromAiChatResponse(AiChatResponse response)
    {
        var contents = new List<AIContent>();
        var hasToolCalls = response.ToolCalls is { Count: > 0 };
        if (!string.IsNullOrEmpty(response.Text) || !hasToolCalls)
        {
            contents.Add(new TextContent(response.Text ?? ""));
        }

        if (hasToolCalls)
        {
            foreach (var call in response.ToolCalls!)
            {
                contents.Add(new FunctionCallContent(
                    callId: call.Id ?? call.Name,
                    name: call.Name,
                    arguments: ParseArguments(call.ArgumentsJson)));
            }
        }

        var message = new ChatMessage(ChatRole.Assistant, contents);
        var chatResponse = new ChatResponse(message)
        {
            FinishReason = MapFinishReason(response.Finish, response.NativeFinish),
            ModelId = response.Model,
            ResponseId = response.AdapterId,
            Usage = CreateUsage(response.TokensIn, response.TokensOut),
        };

        var properties = new AdditionalPropertiesDictionary();
        if (!string.IsNullOrWhiteSpace(response.AdapterId))
        {
            properties[AdapterIdKey] = response.AdapterId;
        }

        if (response.Finish is { } finish)
        {
            properties[FinishKey] = finish;
        }

        if (response.NativeFinish is { } nativeFinish)
        {
            properties[NativeFinishKey] = nativeFinish;
        }

        if (properties.Count > 0)
        {
            chatResponse.AdditionalProperties = properties;
        }

        return chatResponse;
    }

    internal static IDictionary<string, object?> ParseArguments(string? argumentsJson)
    {
        if (string.IsNullOrWhiteSpace(argumentsJson))
        {
            return new Dictionary<string, object?>();
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, object?>>(argumentsJson)
                ?? new Dictionary<string, object?>();
        }
        catch (JsonException)
        {
            return new Dictionary<string, object?>();
        }
    }

    // Koan's finish word to Microsoft.Extensions.AI's: a refusal has no word there, so it keeps the native string.
    private static ChatFinishReason? MapFinishReason(AiFinishReason? finish, string? native) => finish switch
    {
        AiFinishReason.Stop => ChatFinishReason.Stop,
        AiFinishReason.Length => ChatFinishReason.Length,
        AiFinishReason.ToolCalls => ChatFinishReason.ToolCalls,
        AiFinishReason.Blocked => ChatFinishReason.ContentFilter,
        _ => string.IsNullOrWhiteSpace(native) ? null : new ChatFinishReason(native)
    };

    // Microsoft.Extensions.AI's finish word to Koan's; one it does not name maps to nothing.
    private static AiFinishReason? FinishOf(ChatFinishReason? reason)
        => reason is not { } known ? null
            : known == ChatFinishReason.Stop ? AiFinishReason.Stop
            : known == ChatFinishReason.Length ? AiFinishReason.Length
            : known == ChatFinishReason.ToolCalls ? AiFinishReason.ToolCalls
            : known == ChatFinishReason.ContentFilter ? AiFinishReason.Blocked
            : null;

    public static AiChatChunk ToAiChatChunk(ChatResponseUpdate update, int index)
    {
        var carried = update.AdditionalProperties is { } properties &&
                      properties.TryGetValue(ChunkKey, out var raw) && raw is AiChatChunk chunk
            ? chunk
            : new AiChatChunk();

        return carried with
        {
            DeltaText = string.IsNullOrEmpty(update.Text) ? null : update.Text,
            Index = index,
            Model = update.ModelId,
            AdapterId = update.ResponseId,
        };
    }

    public static ChatResponseUpdate FromAiChatChunk(AiChatChunk chunk)
    {
        var contents = new List<AIContent> { new TextContent(chunk.DeltaText ?? "") };
        foreach (var call in chunk.ToolCalls ?? [])
        {
            contents.Add(new FunctionCallContent(call.Id ?? call.Name, call.Name, ParseArguments(call.ArgumentsJson)));
        }

        if (CreateUsage(chunk.TokensIn, chunk.TokensOut) is { } usage)
        {
            contents.Add(new UsageContent(usage));
        }

        return new ChatResponseUpdate(ChatRole.Assistant, contents)
        {
            ModelId = chunk.Model,
            ResponseId = chunk.AdapterId,
            FinishReason = MapFinishReason(chunk.Finish, chunk.NativeFinish),
            AdditionalProperties = new AdditionalPropertiesDictionary { [ChunkKey] = chunk }
        };
    }

    public static AiEmbeddingsResponse ToAiEmbeddingsResponse(GeneratedEmbeddings<Embedding<float>> embeddings)
    {
        var vectors = embeddings.Select(e => e.Vector.ToArray()).ToList();
        var first = embeddings.FirstOrDefault();

        return new AiEmbeddingsResponse
        {
            Vectors = vectors,
            Model = first?.ModelId,
            Dimension = first?.Dimensions,
        };
    }

    public static GeneratedEmbeddings<Embedding<float>> FromAiEmbeddingsResponse(AiEmbeddingsResponse response)
    {
        var generated = new GeneratedEmbeddings<Embedding<float>>();
        foreach (var vector in response.Vectors)
        {
            generated.Add(new Embedding<float>(vector.AsMemory())
            {
                ModelId = response.Model,
            });
        }

        return generated;
    }

    private static UsageDetails? CreateUsage(int? input, int? output)
    {
        if (input is null && output is null)
        {
            return null;
        }

        return new UsageDetails
        {
            InputTokenCount = input,
            OutputTokenCount = output,
        };
    }
}
