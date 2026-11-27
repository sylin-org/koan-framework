using System.Runtime.InteropServices;
using System.Text;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;

namespace Koan.AI;

/// <summary>
/// First-class multimodal binary/text attachment passed across Koan AI facades and adapters.
/// </summary>
public sealed record AiAttachment(byte[] Data, string MimeType, string? FileName = null)
{
    public static AiAttachment FromBytes(byte[] data, string mimeType, string? fileName = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(mimeType);

        return new AiAttachment(
            data,
            mimeType.Trim(),
            string.IsNullOrWhiteSpace(fileName) ? null : fileName.Trim());
    }

    public static AiAttachment FromFile(string path, string? mimeType = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var bytes = File.ReadAllBytes(path);
        var fileName = Path.GetFileName(path);
        var effectiveMime = string.IsNullOrWhiteSpace(mimeType)
            ? InferMimeType(path)
            : mimeType.Trim();

        return new AiAttachment(bytes, effectiveMime, string.IsNullOrWhiteSpace(fileName) ? null : fileName);
    }

    public static AiAttachment FromText(
        string text,
        string fileName = "attachment.txt",
        string mimeType = "text/plain")
    {
        ArgumentNullException.ThrowIfNull(text);

        var effectiveName = string.IsNullOrWhiteSpace(fileName) ? "attachment.txt" : fileName.Trim();
        var effectiveMime = string.IsNullOrWhiteSpace(mimeType) ? "text/plain" : mimeType.Trim();
        return new AiAttachment(Encoding.UTF8.GetBytes(text), effectiveMime, effectiveName);
    }

    public static string InferMimeType(string pathOrExtension)
    {
        if (string.IsNullOrWhiteSpace(pathOrExtension))
        {
            return "application/octet-stream";
        }

        var trimmed = pathOrExtension.Trim();
        var ext = trimmed.StartsWith('.') && !trimmed.Contains('/') && !trimmed.Contains('\\')
            ? trimmed
            : Path.GetExtension(trimmed);

        return ext.ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            ".pdf" => "application/pdf",
            ".txt" => "text/plain",
            ".md" => "text/markdown",
            ".json" => "application/json",
            ".csv" => "text/csv",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            _ => "application/octet-stream"
        };
    }
}

/// <summary>
/// Normalizes attachments across <see cref="ChatOptions"/>, <see cref="AiMessagePart"/>s, and <see cref="AiChatRequest"/>
/// into a single canonical list without duplicating underlying byte arrays.
/// </summary>
public static class AiAttachmentNormalizer
{
    public static IReadOnlyList<AiAttachment> FromChatOptions(ChatOptions? options)
    {
        if (options is null)
        {
            return [];
        }

        var result = new List<AiAttachment>();

        if (options.Image is { Length: > 0 } imageBytes)
        {
            var mime = string.IsNullOrWhiteSpace(options.ImageMimeType)
                ? "image/jpeg"
                : options.ImageMimeType.Trim();
            AddUnique(result, new AiAttachment(imageBytes, mime));
        }

        if (options.Attachments is { Count: > 0 })
        {
            foreach (var attachment in options.Attachments)
            {
                if (attachment is { Data.Length: > 0 })
                {
                    AddUnique(result, attachment);
                }
            }
        }

        if (options.Messages is { Count: > 0 })
        {
            CollectFromMessages(options.Messages, result);
        }

        return result;
    }

    public static IReadOnlyList<AiAttachment> FromChatRequest(AiChatRequest? request)
        => request is null ? [] : FromMessages(request.Messages);

    public static IReadOnlyList<AiAttachment> FromMessages(IEnumerable<AiMessage>? messages)
    {
        if (messages is null)
        {
            return [];
        }

        var result = new List<AiAttachment>();
        CollectFromMessages(messages, result);
        return result;
    }

    internal static string MapPartType(string mimeType)
    {
        if (mimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return "image";
        }

        if (mimeType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase))
        {
            return "pdf";
        }

        if (mimeType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
        {
            return "audio";
        }

        return "binary";
    }

    internal static string InferExtension(string? mimeType)
    {
        if (string.IsNullOrWhiteSpace(mimeType))
        {
            return ".bin";
        }

        return mimeType.Trim().ToLowerInvariant() switch
        {
            "image/png" => ".png",
            "image/jpeg" or "image/jpg" => ".jpg",
            "image/webp" => ".webp",
            "image/gif" => ".gif",
            "application/pdf" => ".pdf",
            "text/plain" => ".txt",
            "text/markdown" => ".md",
            "application/json" => ".json",
            "text/csv" => ".csv",
            "audio/mpeg" or "audio/mp3" => ".mp3",
            "audio/wav" or "audio/x-wav" => ".wav",
            _ => ".bin"
        };
    }

    internal static IReadOnlyList<AiAttachment> Merge(
        IReadOnlyList<AiAttachment>? first,
        IReadOnlyList<AiAttachment>? second)
    {
        var result = new List<AiAttachment>();

        if (first is { Count: > 0 })
        {
            foreach (var item in first)
            {
                if (item is { Data.Length: > 0 })
                {
                    AddUnique(result, item);
                }
            }
        }

        if (second is { Count: > 0 })
        {
            foreach (var item in second)
            {
                if (item is { Data.Length: > 0 })
                {
                    AddUnique(result, item);
                }
            }
        }

        return result;
    }

    private static void CollectFromMessages(IEnumerable<AiMessage> messages, List<AiAttachment> target)
    {
        foreach (var message in messages)
        {
            if (message.Parts is not { Count: > 0 })
            {
                continue;
            }

            foreach (var part in message.Parts)
            {
                if (part.Type.Equals("text", StringComparison.OrdinalIgnoreCase) ||
                    part.Type.Equals("tool-call", StringComparison.OrdinalIgnoreCase) ||
                    part.Type.Equals("tool-result", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                byte[]? bytes = part.Data switch
                {
                    byte[] arr => arr,
                    ReadOnlyMemory<byte> mem => ExtractBytes(mem),
                    _ => null
                };

                if (bytes is null || bytes.Length == 0)
                {
                    continue;
                }

                var mime = !string.IsNullOrWhiteSpace(part.MimeType)
                    ? part.MimeType.Trim()
                    : part.Type.ToLowerInvariant() switch
                    {
                        "image" => "image/jpeg",
                        "pdf" => "application/pdf",
                        "audio" => "audio/mpeg",
                        _ => "application/octet-stream"
                    };

                AddUnique(target, new AiAttachment(bytes, mime, part.FileName));
            }
        }
    }

    private static byte[] ExtractBytes(ReadOnlyMemory<byte> memory)
    {
        if (MemoryMarshal.TryGetArray(memory, out var segment) &&
            segment.Array is not null &&
            segment.Offset == 0 &&
            segment.Count == segment.Array.Length)
        {
            return segment.Array;
        }

        return memory.ToArray();
    }

    private static void AddUnique(List<AiAttachment> target, AiAttachment candidate)
    {
        for (var i = 0; i < target.Count; i++)
        {
            if (ReferenceEquals(target[i].Data, candidate.Data))
            {
                if (string.IsNullOrWhiteSpace(target[i].FileName) && !string.IsNullOrWhiteSpace(candidate.FileName))
                {
                    target[i] = target[i] with { FileName = candidate.FileName };
                }

                return;
            }
        }

        target.Add(candidate);
    }
}
