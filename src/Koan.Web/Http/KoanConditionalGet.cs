using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Koan.Web.Http;

/// <summary>
/// Conditional <c>GET</c>/<c>HEAD</c> helpers with RFC 9110 §8.8.3.2 weak <c>ETag</c> comparison so
/// reverse-proxy/CDN downgrades (<c>W/"..."</c>) continue to yield <c>304 Not Modified</c>.
/// </summary>
public static class KoanConditionalGet
{
    /// <summary>
    /// Default <c>Cache-Control</c>: <c>private, no-cache</c>. Every reuse revalidates and no shared cache
    /// (proxy, CDN) stores the response, so a per-reader or per-tenant answer is never served to someone else
    /// (RFC 9111 §3.5, §5.2.2.4, §5.2.2.7).
    /// </summary>
    public const string DefaultCacheControl = "private, no-cache";

    /// <summary>
    /// <c>public, max-age=0, must-revalidate</c>: lets shared caches store the response and revalidate it with the
    /// <c>ETag</c>. Pass it deliberately, and only for responses that are identical for every reader.
    /// </summary>
    public const string PublicRevalidate = "public, max-age=0, must-revalidate";

    /// <summary>
    /// Ensures <paramref name="etag"/> is in quoted HTTP entity-tag form (<c>"v1"</c>), preserving an
    /// existing <c>W/"..."</c> weak tag when already well-formed.
    /// </summary>
    public static string NormalizeETag(string etag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(etag);

        var trimmed = etag.Trim();
        if (trimmed.StartsWith("W/\"", StringComparison.Ordinal) && trimmed.EndsWith('"') && trimmed.Length >= 4)
        {
            return trimmed;
        }

        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            return trimmed;
        }

        var inner = trimmed.Trim('"').Replace("\"", string.Empty, StringComparison.Ordinal);
        if (inner.Length == 0)
        {
            throw new ArgumentException("ETag cannot be empty after normalization.", nameof(etag));
        }

        return $"\"{inner}\"";
    }

    /// <summary>
    /// Evaluates <c>If-None-Match</c> on <paramref name="request"/> against <paramref name="etag"/> using
    /// RFC 9110 §8.8.3.2 weak comparison.
    /// </summary>
    public static bool MatchesIfNoneMatch(HttpRequest request, string etag)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(etag))
        {
            return false;
        }

        var values = request.Headers.IfNoneMatch;
        if (values.Count == 0)
        {
            return false;
        }

        for (var i = 0; i < values.Count; i++)
        {
            if (MatchesIfNoneMatch(values[i], etag))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Evaluates an <c>If-None-Match</c> header value against <paramref name="etag"/>, supporting <c>*</c>,
    /// comma-separated entity-tag lists (including quoted strings containing commas), and weak-tag downgrades
    /// (<c>W/"..."</c> matching <c>"..."</c>).
    /// </summary>
    public static bool MatchesIfNoneMatch(string? ifNoneMatchHeader, string etag)
    {
        if (string.IsNullOrWhiteSpace(ifNoneMatchHeader) || string.IsNullOrWhiteSpace(etag))
        {
            return false;
        }

        var targetOpaque = StripWeakPrefix(NormalizeETag(etag).AsSpan());
        var span = ifNoneMatchHeader.AsSpan();
        var inQuotes = false;
        var start = 0;

        for (var i = 0; i <= span.Length; i++)
        {
            if (i < span.Length)
            {
                var ch = span[i];
                if (ch == '"')
                {
                    inQuotes = !inQuotes;
                    continue;
                }

                if (ch != ',' || inQuotes)
                {
                    continue;
                }
            }

            var token = span[start..i].Trim();
            start = i + 1;

            if (token.IsEmpty)
            {
                continue;
            }

            if (token.SequenceEqual("*"))
            {
                return true;
            }

            var candidateOpaque = StripWeakPrefix(token);
            if (candidateOpaque.Length >= 2 &&
                candidateOpaque[0] == '"' &&
                candidateOpaque[^1] == '"' &&
                candidateOpaque.Equals(targetOpaque, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Stamps <c>ETag</c> and optional <c>Cache-Control</c> on <paramref name="context"/> and returns
    /// <c>304 Not Modified</c> when <c>If-None-Match</c> matches; otherwise returns <c>null</c> so the caller
    /// can proceed with a <c>200 OK</c> response carrying the stamped headers. <paramref name="cacheControl"/>
    /// defaults to <see cref="DefaultCacheControl"/> (<c>private, no-cache</c>); pass <see cref="PublicRevalidate"/>
    /// to opt into shared caching, or <c>null</c> to leave <c>Cache-Control</c> untouched.
    /// </summary>
    public static IResult? TryNotModified(
        HttpContext context,
        string etag,
        string? cacheControl = DefaultCacheControl)
    {
        ArgumentNullException.ThrowIfNull(context);

        var normalized = NormalizeETag(etag);
        context.Response.Headers[HeaderNames.ETag] = normalized;

        if (!string.IsNullOrWhiteSpace(cacheControl))
        {
            context.Response.Headers[HeaderNames.CacheControl] = cacheControl;
        }

        return MatchesIfNoneMatch(context.Request, normalized)
            ? Results.StatusCode(StatusCodes.Status304NotModified)
            : null;
    }

    private static ReadOnlySpan<char> StripWeakPrefix(ReadOnlySpan<char> entityTag)
        => entityTag.StartsWith("W/", StringComparison.Ordinal) ? entityTag[2..] : entityTag;
}
