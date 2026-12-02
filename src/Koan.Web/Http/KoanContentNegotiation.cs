using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Koan.Web.Http;

/// <summary>
/// Negotiated response representation for an HTTP resource.
/// </summary>
public enum KoanRepresentation
{
    Html,
    Json,
    Markdown,
}

/// <summary>
/// Resolves extension-suffix (<c>.md</c>, <c>.json</c>, <c>.html</c>) and <c>Accept</c> header content
/// negotiation, and serves agent-friendly <c>text/markdown</c> responses with <c>Vary: Accept</c>.
/// </summary>
public static class KoanContentNegotiation
{
    private const string MarkdownContentType = "text/markdown; charset=utf-8";

    /// <summary>
    /// Resolves the target <see cref="KoanRepresentation"/> and stripped slug from <paramref name="routeSlug"/>
    /// suffix when present, otherwise from <paramref name="request"/>'s <c>Accept</c> header.
    /// </summary>
    public static (string CleanSlug, KoanRepresentation Format) Resolve(HttpRequest request, string? routeSlug = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        var slug = routeSlug ?? string.Empty;
        if (slug.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            return (slug[..^3], KoanRepresentation.Markdown);
        }

        if (slug.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            return (slug[..^5], KoanRepresentation.Json);
        }

        if (slug.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
        {
            return (slug[..^5], KoanRepresentation.Html);
        }

        return (slug, NegotiateFromAccept(request));
    }

    /// <summary>
    /// Returns a <c>text/markdown; charset=utf-8</c> result with <c>Vary: Accept</c>, short-circuiting to
    /// <c>304 Not Modified</c> via <see cref="KoanConditionalGet.TryNotModified"/> when <paramref name="etag"/>
    /// (and optionally <paramref name="context"/>) are provided.
    /// </summary>
    public static IResult Markdown(string markdown, string? etag = null, HttpContext? context = null)
        => Markdown(markdown, etag, context, KoanConditionalGet.DefaultCacheControl);

    /// <summary>
    /// Same as the three-argument <c>Markdown</c>, stamping <paramref name="cacheControl"/>
    /// on both the <c>200</c> and the <c>304</c> when <paramref name="etag"/> is given. Pass
    /// <see cref="KoanConditionalGet.PublicRevalidate"/> to let shared caches store a reader-independent
    /// response, or <c>null</c> to leave <c>Cache-Control</c> untouched.
    /// </summary>
    public static IResult Markdown(string markdown, string? etag, HttpContext? context, string? cacheControl)
    {
        ArgumentNullException.ThrowIfNull(markdown);

        if (context is not null)
        {
            EnsureVaryAccept(context.Response.Headers);
            if (!string.IsNullOrWhiteSpace(etag) &&
                KoanConditionalGet.TryNotModified(context, etag, cacheControl) is { } notModified)
            {
                return notModified;
            }

            return new MarkdownResult(markdown, etag: null, cacheControl);
        }

        return new MarkdownResult(markdown, etag, cacheControl);
    }

    private static KoanRepresentation NegotiateFromAccept(HttpRequest request)
    {
        var acceptHeader = request.Headers.Accept;
        if (acceptHeader.Count == 0 ||
            !MediaTypeHeaderValue.TryParseList(acceptHeader, out var mediaTypes) ||
            mediaTypes.Count == 0)
        {
            return KoanRepresentation.Html;
        }

        var markdownScore = (-1.0, int.MaxValue);
        var jsonScore = (-1.0, int.MaxValue);
        var htmlScore = (-1.0, int.MaxValue);

        for (var i = 0; i < mediaTypes.Count; i++)
        {
            var entry = mediaTypes[i];
            var quality = entry.Quality ?? 1.0;
            if (quality <= 0.0)
            {
                continue;
            }

            var type = entry.MediaType;
            if (type.Equals("text/markdown", StringComparison.OrdinalIgnoreCase) ||
                type.Equals("text/x-markdown", StringComparison.OrdinalIgnoreCase))
            {
                markdownScore = BestScore(markdownScore, quality, i);
            }
            else if (type.Equals("application/json", StringComparison.OrdinalIgnoreCase))
            {
                jsonScore = BestScore(jsonScore, quality, i);
            }
            else if (type.Equals("text/html", StringComparison.OrdinalIgnoreCase) ||
                     type.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase))
            {
                htmlScore = BestScore(htmlScore, quality, i);
            }
        }

        if (markdownScore.Item1 > 0.0 && ComparePreference(markdownScore, htmlScore) >= 0)
        {
            return ComparePreference(jsonScore, markdownScore) > 0
                ? KoanRepresentation.Json
                : KoanRepresentation.Markdown;
        }

        if (jsonScore.Item1 > 0.0 && ComparePreference(jsonScore, htmlScore) > 0)
        {
            return KoanRepresentation.Json;
        }

        return KoanRepresentation.Html;
    }

    private static (double Quality, int Index) BestScore((double Quality, int Index) current, double quality, int index)
        => quality > current.Quality ? (quality, index) : current;

    private static int ComparePreference((double Quality, int Index) left, (double Quality, int Index) right)
    {
        var qCmp = left.Quality.CompareTo(right.Quality);
        return qCmp != 0 ? qCmp : right.Index.CompareTo(left.Index);
    }

    internal static void EnsureVaryAccept(IHeaderDictionary headers)
    {
        var existing = headers.Vary;
        for (var i = 0; i < existing.Count; i++)
        {
            var value = existing[i];
            if (value is null)
            {
                continue;
            }

            var parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var part in parts)
            {
                if (part.Equals(HeaderNames.Accept, StringComparison.OrdinalIgnoreCase) || part == "*")
                {
                    return;
                }
            }
        }

        headers.Append(HeaderNames.Vary, HeaderNames.Accept);
    }

    private sealed class MarkdownResult(string markdown, string? etag, string? cacheControl)
        : IResult, IStatusCodeHttpResult, IContentTypeHttpResult
    {
        public int? StatusCode => StatusCodes.Status200OK;
        public string ContentType => MarkdownContentType;

        public async Task ExecuteAsync(HttpContext httpContext)
        {
            ArgumentNullException.ThrowIfNull(httpContext);

            EnsureVaryAccept(httpContext.Response.Headers);
            if (!string.IsNullOrWhiteSpace(etag) &&
                KoanConditionalGet.TryNotModified(httpContext, etag, cacheControl) is { } notModified)
            {
                await notModified.ExecuteAsync(httpContext).ConfigureAwait(false);
                return;
            }

            httpContext.Response.StatusCode = StatusCodes.Status200OK;
            httpContext.Response.ContentType = MarkdownContentType;
            await httpContext.Response.WriteAsync(markdown, Encoding.UTF8, httpContext.RequestAborted)
                .ConfigureAwait(false);
        }
    }
}
