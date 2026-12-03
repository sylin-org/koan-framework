using Koan.AI.Contracts.Models;

namespace Koan.AI;

/// <summary>
/// What a message part carries, read once for every adapter (Ai§5 T7): its bytes or its URL, its MIME type, and its
/// kind. An adapter supplies only the vendor block shape for each kind.
/// </summary>
/// <remarks>
/// Bytes come from an <see cref="AiAttachment"/>, a byte array or memory, a <c>data:</c> URI, or a base64 string on an
/// image or PDF part. An <c>http(s)</c> string passes through as a URL. A MIME type that is missing or
/// <c>application/octet-stream</c> is sniffed from the bytes' magic numbers; failing that, the part's type names it.
/// Text, tool-call and tool-result parts carry no media.
/// </remarks>
public static partial class AiMedia
{
    private const string OctetStream = "application/octet-stream";

    /// <summary>The media <paramref name="part"/> carries, or null when it carries none.</summary>
    public static AiMediaItem? Of(AiMessagePart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (IsConversational(part.Type)) return null;

        var declared = string.IsNullOrWhiteSpace(part.MimeType) ? null : part.MimeType.Trim();
        switch (part.Data)
        {
            case AiAttachment attachment:
                return Item(attachment.Data, attachment.MimeType, part.Type, attachment.FileName ?? part.FileName);
            case byte[] bytes when bytes.Length > 0:
                return Item(bytes, declared, part.Type, part.FileName);
            case ReadOnlyMemory<byte> memory when memory.Length > 0:
                return Item(memory, declared, part.Type, part.FileName);
            case string { Length: > 0 } text:
                return FromString(text, declared, part);
            default:
                return null;
        }
    }

    /// <summary>The MIME type <paramref name="bytes"/> announce by their magic number, or null.</summary>
    public static string? Sniff(ReadOnlySpan<byte> bytes) => bytes switch
    {
        [0x89, 0x50, 0x4E, 0x47, ..] => "image/png",
        [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
        [0x47, 0x49, 0x46, 0x38, ..] => "image/gif",
        [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => "image/webp",
        [0x25, 0x50, 0x44, 0x46, ..] => "application/pdf",
        _ => null
    };

    private static AiMediaItem? FromString(string text, string? declared, AiMessagePart part)
    {
        if (Uri.TryCreate(text, UriKind.Absolute, out var url) &&
            (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp))
        {
            var mime = declared ?? DefaultMime(part.Type);
            return new AiMediaItem(KindOf(mime), mime) { Url = url, Label = part.FileName };
        }

        if (text.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && text.IndexOf(',') is var comma and > 5)
        {
            var header = text[5..comma];
            var semi = header.IndexOf(';');
            var named = (semi >= 0 ? header[..semi] : header).Trim();
            var payload = text[(comma + 1)..];
            var bytes = header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase)
                ? Convert.FromBase64String(payload)
                : System.Text.Encoding.UTF8.GetBytes(Uri.UnescapeDataString(payload));
            return Item(bytes, named.Length > 0 ? named : declared, part.Type, part.FileName);
        }

        var carriesBinary = part.Type.Equals("image", StringComparison.OrdinalIgnoreCase) ||
                            part.Type.Equals("pdf", StringComparison.OrdinalIgnoreCase) ||
                            declared is { } named2 && KindOf(named2) is AiMediaKind.Image or AiMediaKind.Pdf;
        if (carriesBinary)
        {
            var buffer = new byte[text.Length * 3 / 4 + 3];
            if (Convert.TryFromBase64String(text, buffer, out var written))
                return Item(buffer.AsMemory(0, written), declared, part.Type, part.FileName);
        }

        return new AiMediaItem(AiMediaKind.Text, declared ?? "text/plain")
        {
            Bytes = System.Text.Encoding.UTF8.GetBytes(text),
            Label = part.FileName ?? part.Text
        };
    }

    private static AiMediaItem Item(ReadOnlyMemory<byte> bytes, string? declared, string partType, string? label)
    {
        var mime = declared is { Length: > 0 } named && !named.Equals(OctetStream, StringComparison.OrdinalIgnoreCase)
            ? named.Trim()
            : Sniff(bytes.Span) ?? DefaultMime(partType);
        return new AiMediaItem(KindOf(mime), mime) { Bytes = bytes, Label = label };
    }

    private static AiMediaKind KindOf(string mime)
        => mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? AiMediaKind.Image
            : mime.Equals("application/pdf", StringComparison.OrdinalIgnoreCase) ? AiMediaKind.Pdf
            : mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ? AiMediaKind.Audio
            : mime.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ||
              mime.Equals("application/json", StringComparison.OrdinalIgnoreCase) ? AiMediaKind.Text
            : AiMediaKind.Binary;

    private static string DefaultMime(string partType) => partType.ToLowerInvariant() switch
    {
        "image" => "image/jpeg",
        "pdf" => "application/pdf",
        "audio" => "audio/mpeg",
        _ => OctetStream
    };

    private static bool IsConversational(string type)
        => type.Equals("text", StringComparison.OrdinalIgnoreCase) ||
           type.Equals("tool-call", StringComparison.OrdinalIgnoreCase) ||
           type.Equals("tool-result", StringComparison.OrdinalIgnoreCase);
}

/// <summary>The kind of media a part carries, which decides the vendor block an adapter writes for it.</summary>
public enum AiMediaKind
{
    /// <summary>An image.</summary>
    Image,

    /// <summary>A PDF document.</summary>
    Pdf,

    /// <summary>Audio.</summary>
    Audio,

    /// <summary>Text (plain, Markdown, CSV, JSON).</summary>
    Text,

    /// <summary>Anything else.</summary>
    Binary
}

/// <summary>One part's media as <see cref="AiMedia.Of"/> read it: bytes or a URL, never both.</summary>
/// <param name="Kind">What the media is.</param>
/// <param name="MimeType">Its MIME type, declared or sniffed.</param>
public sealed record AiMediaItem(AiMediaKind Kind, string MimeType)
{
    /// <summary>The media's bytes; empty when it is a <see cref="Url"/>.</summary>
    public ReadOnlyMemory<byte> Bytes { get; init; }

    /// <summary>Where the media is, for a provider that fetches it; null when it is <see cref="Bytes"/>.</summary>
    public Uri? Url { get; init; }

    /// <summary>A file name or caption the caller gave it.</summary>
    public string? Label { get; init; }

    /// <summary>The bytes as base64.</summary>
    public string Base64 => Convert.ToBase64String(Bytes.Span);

    /// <summary>The bytes read as UTF-8 text, headed by the label when there is one.</summary>
    public string Text
    {
        get
        {
            var text = System.Text.Encoding.UTF8.GetString(Bytes.Span);
            return string.IsNullOrWhiteSpace(Label) ? text : $"--- {Label} ---\n{text}";
        }
    }
}
