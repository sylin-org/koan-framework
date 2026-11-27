using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Koan.AI.Contracts.Models;
using Koan.Core.Json;
using Microsoft.Extensions.AI;

namespace Koan.AI.Pipeline;

internal static class ChatMessageMapper
{
    public static List<ChatMessage> ToChatMessages(IEnumerable<AiMessage> source)
    {
        List<ChatMessage> result = new();
        foreach (var message in source)
        {
            var role = string.IsNullOrWhiteSpace(message.Role) ? ChatRole.User : new ChatRole(message.Role!);
            var contents = new List<AIContent>();

            if (message.Parts is { Count: > 0 })
            {
                foreach (var part in message.Parts)
                {
                    if (part.Type.Equals("text", StringComparison.OrdinalIgnoreCase) && part.Text is not null)
                    {
                        contents.Add(new TextContent(part.Text));
                    }
                    else if (part.Type.Equals("image", StringComparison.OrdinalIgnoreCase)
                        || part.Type.Equals("pdf", StringComparison.OrdinalIgnoreCase)
                        || part.Type.Equals("audio", StringComparison.OrdinalIgnoreCase)
                        || part.Type.Equals("binary", StringComparison.OrdinalIgnoreCase)
                        || part.Type.Equals("data", StringComparison.OrdinalIgnoreCase)
                        || part.Type.Equals("file", StringComparison.OrdinalIgnoreCase))
                    {
                        var mime = string.IsNullOrWhiteSpace(part.MimeType)
                            ? part.Type.ToLowerInvariant() switch
                            {
                                "image" => "image/jpeg",
                                "pdf" => "application/pdf",
                                "audio" => "audio/mpeg",
                                _ => "application/octet-stream"
                            }
                            : part.MimeType;
                        if (part.Data is byte[] bytes)
                        {
                            contents.Add(new DataContent(bytes, mime));
                        }
                        else if (part.Data is ReadOnlyMemory<byte> memory)
                        {
                            contents.Add(new DataContent(memory, mime));
                        }
                    }
                    else if (part.Type.Equals("tool-call", StringComparison.OrdinalIgnoreCase))
                    {
                        if (TryReadToolCall(part, out var toolCall))
                        {
                            contents.Add(new FunctionCallContent(
                                callId: toolCall.Id ?? toolCall.Name,
                                name: toolCall.Name,
                                arguments: ChatResponseMapper.ParseArguments(toolCall.ArgumentsJson)));
                        }
                    }
                    else if (part.Type.Equals("tool-result", StringComparison.OrdinalIgnoreCase))
                    {
                        if (part.Data is ToolResultPartData resultData)
                        {
                            contents.Add(new FunctionResultContent(resultData.CallId, resultData.Result));
                        }
                        else
                        {
                            var callId = message.ToolCallId ?? message.Name ?? "";
                            contents.Add(new FunctionResultContent(callId, part.Data ?? part.Text));
                        }
                    }
                }
            }
            else if (role == ChatRole.Tool && !string.IsNullOrWhiteSpace(message.ToolCallId))
            {
                contents.Add(new FunctionResultContent(message.ToolCallId, message.Content));
            }

            if (contents.Count == 0)
            {
                contents.Add(new TextContent(message.Content ?? ""));
            }

            var chatMessage = new ChatMessage(role, contents)
            {
                AuthorName = message.Name,
                MessageId = message.ToolCallId,
            };

            if (message.Metadata is { Count: > 0 })
            {
                chatMessage.AdditionalProperties ??= new AdditionalPropertiesDictionary();
                foreach (var pair in message.Metadata)
                {
                    chatMessage.AdditionalProperties[pair.Key] = pair.Value;
                }
            }

            result.Add(chatMessage);
        }

        return result;
    }

    public static List<AiMessage> ToAiMessages(IEnumerable<ChatMessage> source)
    {
        List<AiMessage> result = new();
        foreach (var message in source)
        {
            var parts = new List<AiMessagePart>();
            var textFragments = new List<string>();
            var toolCallId = message.MessageId;

            if (message.Contents is { Count: > 0 })
            {
                foreach (var content in message.Contents)
                {
                    switch (content)
                    {
                        case TextContent textContent:
                            parts.Add(new AiMessagePart
                            {
                                Type = "text",
                                Text = textContent.Text,
                            });
                            if (!string.IsNullOrEmpty(textContent.Text))
                            {
                                textFragments.Add(textContent.Text);
                            }
                            break;

                        case DataContent dataContent:
                            var mediaType = dataContent.MediaType;
                            var partType = mediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true
                                ? "image"
                                : string.Equals(mediaType, "application/pdf", StringComparison.OrdinalIgnoreCase)
                                    ? "pdf"
                                    : mediaType?.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) == true
                                        ? "audio"
                                        : "data";
                            parts.Add(new AiMessagePart
                            {
                                Type = partType,
                                Data = dataContent.Data.ToArray(),
                                MimeType = mediaType,
                            });
                            break;

                        case FunctionCallContent callContent:
                            var argsJson = callContent.Arguments is null
                                ? "{}"
                                : JsonSerializer.Serialize(callContent.Arguments, KoanJson.WireOptions);
                            var toolCall = new AiToolCall
                            {
                                Id = callContent.CallId,
                                Name = callContent.Name,
                                ArgumentsJson = argsJson,
                            };
                            parts.Add(new AiMessagePart
                            {
                                Type = "tool-call",
                                Text = argsJson,
                                Data = toolCall,
                                MimeType = "application/json",
                            });
                            toolCallId ??= callContent.CallId;
                            break;

                        case FunctionResultContent resultContent:
                            var serializedResult = SerializeToolResult(resultContent);
                            parts.Add(new AiMessagePart
                            {
                                Type = "tool-result",
                                Text = serializedResult,
                                Data = new ToolResultPartData(resultContent.CallId, resultContent.Result),
                                MimeType = resultContent.Result is string ? "text/plain" : "application/json",
                            });
                            toolCallId ??= resultContent.CallId;
                            if (!string.IsNullOrEmpty(serializedResult))
                            {
                                textFragments.Add(serializedResult);
                            }
                            break;
                    }
                }
            }

            var text = !string.IsNullOrEmpty(message.Text)
                ? message.Text
                : string.Concat(textFragments);

            var aiMessage = new AiMessage(message.Role.Value, text)
            {
                Name = message.AuthorName,
                ToolCallId = toolCallId,
                Parts = parts.Count > 0 ? parts : null,
            };

            if (message.AdditionalProperties is { Count: > 0 })
            {
                var metadata = message.AdditionalProperties
                    .ToDictionary(static pair => pair.Key, static pair => pair.Value?.ToString() ?? "");
                aiMessage = aiMessage with { Metadata = metadata };
            }

            result.Add(aiMessage);
        }

        return result;
    }

    private static string SerializeToolResult(FunctionResultContent resultContent)
    {
        if (resultContent.Result is null)
        {
            return resultContent.Exception?.Message ?? "";
        }

        return resultContent.Result switch
        {
            string s => s,
            JsonElement element => element.ValueKind == JsonValueKind.String
                ? element.GetString() ?? ""
                : element.GetRawText(),
            _ => JsonSerializer.Serialize(resultContent.Result, resultContent.Result.GetType(), KoanJson.WireOptions),
        };
    }

    private static bool TryReadToolCall(AiMessagePart part, out AiToolCall toolCall)
    {
        if (part.Data is AiToolCall direct)
        {
            toolCall = direct;
            return true;
        }

        if (part.Data is JsonElement element && element.ValueKind == JsonValueKind.Object)
        {
            var parsed = element.Deserialize<AiToolCall>(KoanJson.WireOptions);
            if (parsed is not null)
            {
                toolCall = parsed;
                return true;
            }
        }

        toolCall = null!;
        return false;
    }

    private sealed record ToolResultPartData(string CallId, object? Result);
}
