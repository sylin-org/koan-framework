using Microsoft.AspNetCore.Http;

namespace Koan.Media.Web.Infrastructure;

/// <summary>
/// The one chokepoint that decides how stored bytes leave the media surface. The content type is whatever the uploader
/// declared or the extension implied, so it is never trusted to be passive: every response carries
/// <c>X-Content-Type-Options: nosniff</c>; raster images, video and audio are served inline as declared; SVG is served as
/// declared but sandboxed so a direct navigation cannot run its script; any other type is served as
/// <c>application/octet-stream</c> with <c>Content-Disposition: attachment</c>.
/// </summary>
internal static class MediaResponsePolicy
{
    public const string OctetStream = "application/octet-stream";
    public const string Svg = "image/svg+xml";
    public const string SvgSandbox = "sandbox; default-src 'none'";

    /// <summary>Stamps the policy headers on <paramref name="response"/> and returns the content type to serve.</summary>
    public static string Apply(HttpResponse response, string? contentType)
    {
        response.Headers[HttpHeaderNames.XContentTypeOptions] = "nosniff";

        var mediaType = MediaTypeOf(contentType);
        if (mediaType.Equals(Svg, StringComparison.Ordinal))
        {
            response.Headers[HttpHeaderNames.ContentSecurityPolicy] = SvgSandbox;
            return contentType!;
        }

        if (IsPassive(mediaType)) return contentType!;

        response.Headers[HttpHeaderNames.ContentDisposition] = "attachment";
        return OctetStream;
    }

    private static string MediaTypeOf(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType)) return string.Empty;
        var end = contentType.IndexOf(';');
        return (end < 0 ? contentType : contentType[..end]).Trim().ToLowerInvariant();
    }

    // Raster image, video and audio types a browser renders without executing. Any XML-flavoured image type
    // (SVG and its relatives) is excluded: it is a document, not a raster.
    private static bool IsPassive(string mediaType)
        => (mediaType.StartsWith("image/", StringComparison.Ordinal) && !mediaType.Contains("xml", StringComparison.Ordinal) && !mediaType.Contains("svg", StringComparison.Ordinal))
           || mediaType.StartsWith("video/", StringComparison.Ordinal)
           || mediaType.StartsWith("audio/", StringComparison.Ordinal);
}
