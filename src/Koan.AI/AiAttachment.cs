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
