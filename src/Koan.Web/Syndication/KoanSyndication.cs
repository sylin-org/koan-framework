using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml;
using Koan.Web.Http;
using Microsoft.AspNetCore.Http;

namespace Koan.Web.Syndication;

/// <summary>
/// Provider-agnostic syndication feed model rendered to Atom 1.0 (<see cref="KoanSyndication.ToAtomXml"/>)
/// and JSONFeed 1.1 (<see cref="KoanSyndication.ToJsonFeed"/>).
/// </summary>
public sealed record KoanFeed(
    string Id,
    string Title,
    string HomePageUrl,
    string FeedUrl,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<KoanFeedItem> Items,
    string? Description = null,
    string? AuthorName = null);

/// <summary>
/// Single entry within a <see cref="KoanFeed"/>.
/// </summary>
public sealed record KoanFeedItem(
    string Id,
    string Title,
    string Url,
    DateTimeOffset PublishedAt,
    DateTimeOffset? UpdatedAt = null,
    string? Summary = null,
    string? ContentHtml = null,
    string? ContentText = null,
    string? ImageUrl = null,
    IReadOnlyList<string>? Tags = null);

/// <summary>
/// NativeAOT-safe syndication emitters and HTTP result helpers for RFC 4287 Atom 1.0 and JSONFeed 1.1.
/// </summary>
public static class KoanSyndication
{
    private const string AtomNamespace = "http://www.w3.org/2005/Atom";
    private const string AtomContentType = "application/atom+xml; charset=utf-8";
    private const string JsonFeedContentType = "application/feed+json; charset=utf-8";
    private const string JsonFeedVersionUrl = "https://jsonfeed.org/version/1.1";
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Serializes <paramref name="feed"/> as RFC 4287 Atom 1.0 UTF-8 XML using <see cref="XmlWriter"/>.
    /// </summary>
    public static string ToAtomXml(KoanFeed feed)
    {
        ArgumentNullException.ThrowIfNull(feed);

        using var buffer = new MemoryStream();
        var settings = new XmlWriterSettings
        {
            Encoding = Utf8NoBom,
            Indent = true,
            OmitXmlDeclaration = false,
        };

        using (var writer = XmlWriter.Create(buffer, settings))
        {
            writer.WriteStartDocument();
            writer.WriteStartElement("feed", AtomNamespace);

            writer.WriteElementString("id", AtomNamespace, SanitizeXml(feed.Id));
            writer.WriteElementString("title", AtomNamespace, SanitizeXml(feed.Title));
            writer.WriteElementString("updated", AtomNamespace, FormatTimestamp(feed.UpdatedAt));

            if (!string.IsNullOrWhiteSpace(feed.HomePageUrl))
            {
                writer.WriteStartElement("link", AtomNamespace);
                writer.WriteAttributeString("rel", "alternate");
                writer.WriteAttributeString("href", SanitizeXml(feed.HomePageUrl));
                writer.WriteEndElement();
            }

            if (!string.IsNullOrWhiteSpace(feed.FeedUrl))
            {
                writer.WriteStartElement("link", AtomNamespace);
                writer.WriteAttributeString("rel", "self");
                writer.WriteAttributeString("type", "application/atom+xml");
                writer.WriteAttributeString("href", SanitizeXml(feed.FeedUrl));
                writer.WriteEndElement();
            }

            if (!string.IsNullOrWhiteSpace(feed.Description))
            {
                writer.WriteElementString("subtitle", AtomNamespace, SanitizeXml(feed.Description));
            }

            if (!string.IsNullOrWhiteSpace(feed.AuthorName))
            {
                writer.WriteStartElement("author", AtomNamespace);
                writer.WriteElementString("name", AtomNamespace, SanitizeXml(feed.AuthorName));
                writer.WriteEndElement();
            }

            if (feed.Items is not null)
            {
                foreach (var item in feed.Items)
                {
                    WriteAtomEntry(writer, item);
                }
            }

            writer.WriteEndElement();
            writer.WriteEndDocument();
        }

        return Utf8NoBom.GetString(buffer.ToArray());
    }

    /// <summary>
    /// Serializes <paramref name="feed"/> as JSONFeed 1.1 UTF-8 JSON using <see cref="Utf8JsonWriter"/>.
    /// </summary>
    public static string ToJsonFeed(KoanFeed feed)
    {
        ArgumentNullException.ThrowIfNull(feed);

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("version", JsonFeedVersionUrl);
            writer.WriteString("title", feed.Title);

            if (!string.IsNullOrWhiteSpace(feed.HomePageUrl))
            {
                writer.WriteString("home_page_url", feed.HomePageUrl);
            }

            if (!string.IsNullOrWhiteSpace(feed.FeedUrl))
            {
                writer.WriteString("feed_url", feed.FeedUrl);
            }

            if (!string.IsNullOrWhiteSpace(feed.Description))
            {
                writer.WriteString("description", feed.Description);
            }

            if (!string.IsNullOrWhiteSpace(feed.AuthorName))
            {
                writer.WriteStartArray("authors");
                writer.WriteStartObject();
                writer.WriteString("name", feed.AuthorName);
                writer.WriteEndObject();
                writer.WriteEndArray();
            }

            writer.WriteStartArray("items");
            if (feed.Items is not null)
            {
                foreach (var item in feed.Items)
                {
                    WriteJsonFeedItem(writer, item);
                }
            }
            writer.WriteEndArray();

            writer.WriteEndObject();
        }

        return Utf8NoBom.GetString(buffer.ToArray());
    }

    /// <summary>
    /// Serves <paramref name="feed"/> as <c>application/atom+xml; charset=utf-8</c> with optional conditional
    /// <c>ETag</c> short-circuiting via <see cref="KoanConditionalGet"/>.
    /// </summary>
    public static IResult ServeAtom(HttpContext context, KoanFeed feed, string? etag = null)
        => ServeAtom(context, feed, etag, KoanConditionalGet.DefaultCacheControl);

    /// <summary>
    /// Serves <paramref name="feed"/> as Atom, stamping <paramref name="cacheControl"/> on both the <c>200</c> and
    /// the <c>304</c> when <paramref name="etag"/> is given. Pass <see cref="KoanConditionalGet.PublicRevalidate"/>
    /// to let shared caches store a reader-independent feed, or <c>null</c> to leave <c>Cache-Control</c> untouched.
    /// </summary>
    public static IResult ServeAtom(HttpContext context, KoanFeed feed, string? etag, string? cacheControl)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(feed);

        if (!string.IsNullOrWhiteSpace(etag) &&
            KoanConditionalGet.TryNotModified(context, etag, cacheControl) is { } notModified)
        {
            return notModified;
        }

        return Results.Content(ToAtomXml(feed), AtomContentType, Utf8NoBom);
    }

    /// <summary>
    /// Serves <paramref name="feed"/> as <c>application/feed+json; charset=utf-8</c> with optional conditional
    /// <c>ETag</c> short-circuiting via <see cref="KoanConditionalGet"/>.
    /// </summary>
    public static IResult ServeJsonFeed(HttpContext context, KoanFeed feed, string? etag = null)
        => ServeJsonFeed(context, feed, etag, KoanConditionalGet.DefaultCacheControl);

    /// <summary>
    /// Serves <paramref name="feed"/> as JSONFeed, stamping <paramref name="cacheControl"/> on both the <c>200</c>
    /// and the <c>304</c> when <paramref name="etag"/> is given. Pass <see cref="KoanConditionalGet.PublicRevalidate"/>
    /// to let shared caches store a reader-independent feed, or <c>null</c> to leave <c>Cache-Control</c> untouched.
    /// </summary>
    public static IResult ServeJsonFeed(HttpContext context, KoanFeed feed, string? etag, string? cacheControl)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(feed);

        if (!string.IsNullOrWhiteSpace(etag) &&
            KoanConditionalGet.TryNotModified(context, etag, cacheControl) is { } notModified)
        {
            return notModified;
        }

        return Results.Content(ToJsonFeed(feed), JsonFeedContentType, Utf8NoBom);
    }

    private static void WriteAtomEntry(XmlWriter writer, KoanFeedItem item)
    {
        writer.WriteStartElement("entry", AtomNamespace);
        writer.WriteElementString("id", AtomNamespace, SanitizeXml(item.Id));
        writer.WriteElementString("title", AtomNamespace, SanitizeXml(item.Title));

        if (!string.IsNullOrWhiteSpace(item.Url))
        {
            writer.WriteStartElement("link", AtomNamespace);
            writer.WriteAttributeString("rel", "alternate");
            writer.WriteAttributeString("href", SanitizeXml(item.Url));
            writer.WriteEndElement();
        }

        writer.WriteElementString("published", AtomNamespace, FormatTimestamp(item.PublishedAt));
        writer.WriteElementString("updated", AtomNamespace, FormatTimestamp(item.UpdatedAt ?? item.PublishedAt));

        if (!string.IsNullOrWhiteSpace(item.Summary))
        {
            writer.WriteElementString("summary", AtomNamespace, SanitizeXml(item.Summary));
        }

        if (!string.IsNullOrWhiteSpace(item.ContentHtml))
        {
            writer.WriteStartElement("content", AtomNamespace);
            writer.WriteAttributeString("type", "html");
            writer.WriteString(SanitizeXml(item.ContentHtml));
            writer.WriteEndElement();
        }
        else if (!string.IsNullOrWhiteSpace(item.ContentText))
        {
            writer.WriteStartElement("content", AtomNamespace);
            writer.WriteAttributeString("type", "text");
            writer.WriteString(SanitizeXml(item.ContentText));
            writer.WriteEndElement();
        }

        if (!string.IsNullOrWhiteSpace(item.ImageUrl))
        {
            writer.WriteStartElement("link", AtomNamespace);
            writer.WriteAttributeString("rel", "enclosure");
            writer.WriteAttributeString("href", SanitizeXml(item.ImageUrl));
            writer.WriteEndElement();
        }

        if (item.Tags is not null)
        {
            foreach (var tag in item.Tags)
            {
                if (string.IsNullOrWhiteSpace(tag))
                {
                    continue;
                }

                writer.WriteStartElement("category", AtomNamespace);
                writer.WriteAttributeString("term", SanitizeXml(tag));
                writer.WriteEndElement();
            }
        }

        writer.WriteEndElement();
    }

    private static void WriteJsonFeedItem(Utf8JsonWriter writer, KoanFeedItem item)
    {
        writer.WriteStartObject();
        writer.WriteString("id", item.Id);

        if (!string.IsNullOrWhiteSpace(item.Url))
        {
            writer.WriteString("url", item.Url);
        }

        writer.WriteString("title", item.Title);

        if (!string.IsNullOrWhiteSpace(item.ContentHtml))
        {
            writer.WriteString("content_html", item.ContentHtml);
        }

        if (!string.IsNullOrWhiteSpace(item.ContentText))
        {
            writer.WriteString("content_text", item.ContentText);
        }

        if (!string.IsNullOrWhiteSpace(item.Summary))
        {
            writer.WriteString("summary", item.Summary);
        }

        if (!string.IsNullOrWhiteSpace(item.ImageUrl))
        {
            writer.WriteString("image", item.ImageUrl);
        }

        writer.WriteString("date_published", FormatTimestamp(item.PublishedAt));

        if (item.UpdatedAt is { } updatedAt)
        {
            writer.WriteString("date_modified", FormatTimestamp(updatedAt));
        }

        if (item.Tags is { Count: > 0 })
        {
            writer.WriteStartArray("tags");
            foreach (var tag in item.Tags)
            {
                if (!string.IsNullOrWhiteSpace(tag))
                {
                    writer.WriteStringValue(tag);
                }
            }
            writer.WriteEndArray();
        }

        writer.WriteEndObject();
    }

    private static string FormatTimestamp(DateTimeOffset timestamp)
        => timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static string SanitizeXml(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        StringBuilder? sb = null;
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            var valid = i + 1 < value.Length && XmlConvert.IsXmlSurrogatePair(value[i + 1], ch)
                ? true
                : XmlConvert.IsXmlChar(ch);

            if (valid)
            {
                sb?.Append(ch);
                if (i + 1 < value.Length && char.IsHighSurrogate(ch) && char.IsLowSurrogate(value[i + 1]))
                {
                    sb?.Append(value[i + 1]);
                    i++;
                }
            }
            else if (sb is null)
            {
                sb = new StringBuilder(value.Length);
                sb.Append(value, 0, i);
            }
        }

        return sb?.ToString() ?? value;
    }
}
