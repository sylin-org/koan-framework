using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using AwesomeAssertions;
using Koan.Web.Http;
using Koan.Web.OpenGraph;
using Koan.Web.Syndication;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using Xunit;

namespace Koan.Web.WellKnown.Tests;

public sealed class ConditionalETagMarkdownAndSyndicationSpec
{
    [Fact]
    public void ConditionalGet_matches_weak_downgraded_and_quoted_list_etags()
    {
        KoanConditionalGet.NormalizeETag("abc-v2").Should().Be("\"abc-v2\"");
        KoanConditionalGet.MatchesIfNoneMatch("W/\"abc-v2\"", "\"abc-v2\"").Should().BeTrue();
        KoanConditionalGet.MatchesIfNoneMatch("\"tag,with,comma\", W/\"abc-v2\"", "abc-v2").Should().BeTrue();
        KoanConditionalGet.MatchesIfNoneMatch("*", "abc-v2").Should().BeTrue();
        KoanConditionalGet.MatchesIfNoneMatch("\"other\"", "abc-v2").Should().BeFalse();

        var hitCtx = new DefaultHttpContext();
        hitCtx.Request.Headers[HeaderNames.IfNoneMatch] = "W/\"abc-v2\"";
        var hit = KoanConditionalGet.TryNotModified(hitCtx, "abc-v2");
        hit.Should().NotBeNull();
        ((IStatusCodeHttpResult)hit!).StatusCode.Should().Be(StatusCodes.Status304NotModified);
        hitCtx.Response.Headers.ETag.ToString().Should().Be("\"abc-v2\"");
        hitCtx.Response.Headers.CacheControl.ToString().Should().Be("private, no-cache");

        var missCtx = new DefaultHttpContext();
        missCtx.Request.Headers[HeaderNames.IfNoneMatch] = "\"stale\"";
        KoanConditionalGet.TryNotModified(missCtx, "\"abc-v2\"").Should().BeNull();
        missCtx.Response.Headers.ETag.ToString().Should().Be("\"abc-v2\"");
    }

    [Fact]
    public void ContentNegotiation_resolves_md_suffix_and_accept_header_with_vary_accept()
    {
        var req = new DefaultHttpContext().Request;
        KoanContentNegotiation.Resolve(req, "hello-koan.md").Should().Be(("hello-koan", KoanRepresentation.Markdown));
        KoanContentNegotiation.Resolve(req, "hello-koan.json").Should().Be(("hello-koan", KoanRepresentation.Json));
        KoanContentNegotiation.Resolve(req, "hello-koan.html").Should().Be(("hello-koan", KoanRepresentation.Html));

        req.Headers[HeaderNames.Accept] = "text/markdown, text/html;q=0.8";
        KoanContentNegotiation.Resolve(req, "hello-koan").Should().Be(("hello-koan", KoanRepresentation.Markdown));

        req.Headers[HeaderNames.Accept] = "application/json, text/html;q=0.9";
        KoanContentNegotiation.Resolve(req).Should().Be((string.Empty, KoanRepresentation.Json));

        req.Headers[HeaderNames.Accept] = "text/html, application/json";
        KoanContentNegotiation.Resolve(req).Should().Be((string.Empty, KoanRepresentation.Html));

        var okCtx = new DefaultHttpContext();
        var okResult = KoanContentNegotiation.Markdown("# Hello", etag: "md-1", context: okCtx);
        okCtx.Response.Headers.Vary.ToString().Should().Contain("Accept");
        okCtx.Response.Headers.ETag.ToString().Should().Be("\"md-1\"");
        ((IStatusCodeHttpResult)okResult).StatusCode.Should().Be(StatusCodes.Status200OK);
        ((IContentTypeHttpResult)okResult).ContentType.Should().Be("text/markdown; charset=utf-8");

        var notModCtx = new DefaultHttpContext();
        notModCtx.Request.Headers[HeaderNames.IfNoneMatch] = "W/\"md-1\"";
        var notModResult = KoanContentNegotiation.Markdown("# Hello", etag: "md-1", context: notModCtx);
        notModCtx.Response.Headers.Vary.ToString().Should().Contain("Accept");
        ((IStatusCodeHttpResult)notModResult).StatusCode.Should().Be(StatusCodes.Status304NotModified);
    }

    [Fact]
    public void Syndication_emits_valid_atom_1_0_xml_and_jsonfeed_1_1()
    {
        var updated = new DateTimeOffset(2026, 12, 2, 13, 0, 0, TimeSpan.Zero);
        var feed = new KoanFeed(
            Id: "urn:koan:feed:notes",
            Title: "Koan Notes & <Updates>",
            HomePageUrl: "https://example.test/",
            FeedUrl: "https://example.test/feed.xml",
            UpdatedAt: updated,
            Description: "Release stream",
            AuthorName: "Koan",
            Items:
            [
                new KoanFeedItem(
                    Id: "note-1",
                    Title: "First Note",
                    Url: "https://example.test/notes/1",
                    PublishedAt: updated,
                    Summary: "Summary text",
                    ContentHtml: "<p>Hello</p>",
                    Tags: ["koan", "web"]),
            ]);

        var atomDoc = XDocument.Parse(KoanSyndication.ToAtomXml(feed));
        XNamespace atomNs = "http://www.w3.org/2005/Atom";
        atomDoc.Root!.Name.Should().Be(atomNs + "feed");
        atomDoc.Root.Element(atomNs + "title")!.Value.Should().Be("Koan Notes & <Updates>");
        atomDoc.Root.Elements(atomNs + "entry").Should().ContainSingle();

        using var jsonDoc = JsonDocument.Parse(KoanSyndication.ToJsonFeed(feed));
        jsonDoc.RootElement.GetProperty("version").GetString().Should().Be("https://jsonfeed.org/version/1.1");
        jsonDoc.RootElement.GetProperty("items").GetArrayLength().Should().Be(1);
        jsonDoc.RootElement.GetProperty("items")[0].GetProperty("id").GetString().Should().Be("note-1");
    }

    [Fact]
    public void SocialCardSvg_xml_escapes_untrusted_titles_and_renders_1200x630_svg()
    {
        var card = new SocialCardVisual(
            Title: "<script>alert(1)</script> & Long Title That Wraps Cleanly Across Multiple Lines In Card",
            Subtitle: "Sub <tag> & detail",
            Eyebrow: "RELEASE",
            SiteName: "Koan",
            Specs:
            [
                ("RUNTIME", ".NET 10"),
                ("FORMAT", "SVG"),
                ("ETAG", "W/\"v2\""),
                ("NEGOTIATION", ".md"),
                ("EXTRA", "IGNORED"),
            ]);

        var svg = SocialCardSvg.RenderSvg(card);
        svg.Should().Contain("&lt;script&gt;");
        var doc = XDocument.Parse(svg);
        doc.Root!.Name.LocalName.Should().Be("svg");
        doc.Root.Attribute("width")!.Value.Should().Be("1200");
        doc.Root.Attribute("height")!.Value.Should().Be("630");
        doc.Root.Attribute("viewBox")!.Value.Should().Be("0 0 1200 630");
        doc.Descendants().Any(e => e.Name.LocalName == "script").Should().BeFalse();
        svg.Should().NotContain("EXTRA");

        var wideSvg = SocialCardSvg.RenderSvg(card with { Width = 1600, Height = 900 });
        var wideDoc = XDocument.Parse(wideSvg);
        wideDoc.Root!.Name.LocalName.Should().Be("svg");
        wideDoc.Root.Attribute("width")!.Value.Should().Be("1600");
        wideDoc.Root.Attribute("height")!.Value.Should().Be("900");
        wideDoc.Root.Attribute("viewBox")!.Value.Should().Be("0 0 1600 900");

        var clampedDoc = XDocument.Parse(SocialCardSvg.RenderSvg(card with { Width = 120, Height = 80 }));
        clampedDoc.Root!.Attribute("width")!.Value.Should().Be("240");
        clampedDoc.Root.Attribute("height")!.Value.Should().Be("240");
        clampedDoc.Root.Attribute("viewBox")!.Value.Should().Be("0 0 240 240");
    }

    private const string PrivateNoCache = "private, no-cache";
    private const string Family = "\U0001F468‍\U0001F469‍\U0001F467‍\U0001F466";
    private const string Flag = "\U0001F1EF\U0001F1F5";
    private const string Grin = "\U0001F600";
    private const string Ellipsis = "…";

    [Fact]
    public async Task ConditionalGet_defaults_to_private_no_cache_on_200_and_304_for_every_helper()
    {
        KoanConditionalGet.DefaultCacheControl.Should().Be(PrivateNoCache);

        var missCtx = new DefaultHttpContext();
        KoanConditionalGet.TryNotModified(missCtx, "v1").Should().BeNull();
        missCtx.Response.Headers.CacheControl.ToString().Should().Be(PrivateNoCache);

        var hitCtx = NotModifiedContext("v1");
        KoanConditionalGet.TryNotModified(hitCtx, "v1").Should().NotBeNull();
        hitCtx.Response.Headers.CacheControl.ToString().Should().Be(PrivateNoCache);

        var mdOk = new DefaultHttpContext();
        ((IStatusCodeHttpResult)KoanContentNegotiation.Markdown("# Hi", etag: "v1", context: mdOk)).StatusCode.Should().Be(StatusCodes.Status200OK);
        mdOk.Response.Headers.CacheControl.ToString().Should().Be(PrivateNoCache);

        var mdHit = NotModifiedContext("v1");
        ((IStatusCodeHttpResult)KoanContentNegotiation.Markdown("# Hi", etag: "v1", context: mdHit)).StatusCode.Should().Be(StatusCodes.Status304NotModified);
        mdHit.Response.Headers.CacheControl.ToString().Should().Be(PrivateNoCache);

        var mdDeferred = new DefaultHttpContext();
        await KoanContentNegotiation.Markdown("# Hi", etag: "v1").ExecuteAsync(mdDeferred);
        mdDeferred.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        mdDeferred.Response.Headers.CacheControl.ToString().Should().Be(PrivateNoCache);

        var feed = MinimalFeed();
        var atomOk = new DefaultHttpContext();
        KoanSyndication.ServeAtom(atomOk, feed, "v1");
        atomOk.Response.Headers.CacheControl.ToString().Should().Be(PrivateNoCache);

        var atomHit = NotModifiedContext("v1");
        ((IStatusCodeHttpResult)KoanSyndication.ServeAtom(atomHit, feed, "v1")).StatusCode.Should().Be(StatusCodes.Status304NotModified);
        atomHit.Response.Headers.CacheControl.ToString().Should().Be(PrivateNoCache);

        var jsonHit = NotModifiedContext("v1");
        ((IStatusCodeHttpResult)KoanSyndication.ServeJsonFeed(jsonHit, feed, "v1")).StatusCode.Should().Be(StatusCodes.Status304NotModified);
        jsonHit.Response.Headers.CacheControl.ToString().Should().Be(PrivateNoCache);

        var svgOk = new DefaultHttpContext();
        SocialCardSvg.ServeSvg(svgOk, new SocialCardVisual("Card"), "v1");
        svgOk.Response.Headers.CacheControl.ToString().Should().Be(PrivateNoCache);

        var svgHit = NotModifiedContext("v1");
        ((IStatusCodeHttpResult)SocialCardSvg.ServeSvg(svgHit, new SocialCardVisual("Card"), "v1")).StatusCode.Should().Be(StatusCodes.Status304NotModified);
        svgHit.Response.Headers.CacheControl.ToString().Should().Be(PrivateNoCache);
    }

    [Fact]
    public async Task ConditionalGet_honours_an_explicit_public_revalidate_choice_on_200_and_304()
    {
        const string publicValue = KoanConditionalGet.PublicRevalidate;
        publicValue.Should().Be("public, max-age=0, must-revalidate");

        var missCtx = new DefaultHttpContext();
        KoanConditionalGet.TryNotModified(missCtx, "v1", publicValue).Should().BeNull();
        missCtx.Response.Headers.CacheControl.ToString().Should().Be(publicValue);

        var hitCtx = NotModifiedContext("v1");
        KoanConditionalGet.TryNotModified(hitCtx, "v1", publicValue).Should().NotBeNull();
        hitCtx.Response.Headers.CacheControl.ToString().Should().Be(publicValue);

        var untouched = new DefaultHttpContext();
        KoanConditionalGet.TryNotModified(untouched, "v1", cacheControl: null);
        untouched.Response.Headers.ContainsKey(HeaderNames.CacheControl).Should().BeFalse();

        var mdHit = NotModifiedContext("v1");
        KoanContentNegotiation.Markdown("# Hi", etag: "v1", context: mdHit, cacheControl: publicValue);
        mdHit.Response.Headers.CacheControl.ToString().Should().Be(publicValue);

        var mdDeferred = new DefaultHttpContext();
        await KoanContentNegotiation.Markdown("# Hi", etag: "v1", context: null, cacheControl: publicValue).ExecuteAsync(mdDeferred);
        mdDeferred.Response.Headers.CacheControl.ToString().Should().Be(publicValue);

        var feed = MinimalFeed();
        var atomOk = new DefaultHttpContext();
        KoanSyndication.ServeAtom(atomOk, feed, "v1", publicValue);
        atomOk.Response.Headers.CacheControl.ToString().Should().Be(publicValue);

        var jsonOk = new DefaultHttpContext();
        KoanSyndication.ServeJsonFeed(jsonOk, feed, "v1", publicValue);
        jsonOk.Response.Headers.CacheControl.ToString().Should().Be(publicValue);

        var svgHit = NotModifiedContext("v1");
        ((IStatusCodeHttpResult)SocialCardSvg.ServeSvg(svgHit, new SocialCardVisual("Card"), "v1", publicValue)).StatusCode.Should().Be(StatusCodes.Status304NotModified);
        svgHit.Response.Headers.CacheControl.ToString().Should().Be(publicValue);
    }

    [Fact]
    public void SocialCardSvg_cuts_emoji_titles_and_specs_on_grapheme_boundaries_and_stays_well_formed()
    {
        // One group is three text elements (ZWJ family, flag, emoji) and 17 UTF-16 units, so a UTF-16 cut at
        // 33 lands inside a surrogate pair both for the over-long first word and for the full third line.
        var group = Family + Flag + Grin;
        string Groups(int n) => string.Concat(Enumerable.Repeat(group, n));
        var title = string.Join(' ', Groups(20), Groups(4), Groups(4), Groups(5), Groups(6), Groups(2));

        var card = new SocialCardVisual(
            Title: title,
            Specs:
            [
                (string.Concat(Enumerable.Repeat("é", 30)), string.Concat(Enumerable.Repeat(Flag, 40))),
            ]);

        string svg = null!;
        var render = () => svg = SocialCardSvg.RenderSvg(card);
        render.Should().NotThrow();

        HasLoneSurrogate(svg).Should().BeFalse();
        var doc = XDocument.Parse(svg);

        var titleLines = doc.Descendants()
            .Where(e => e.Name.LocalName == "text" && (string?)e.Attribute("font-weight") == "700")
            .Select(e => e.Value)
            .ToList();
        titleLines.Should().HaveCount(3);
        titleLines[0].Should().Be(TakeElements(Groups(20), 33) + Ellipsis);
        titleLines[2].Should().EndWith(Ellipsis);
        var allowed = new HashSet<string>(StringComparer.Ordinal) { Family, Flag, Grin, " ", Ellipsis };
        foreach (var line in titleLines)
        {
            TextElements(line).Should().OnlyContain(element => allowed.Contains(element));
            new StringInfo(line).LengthInTextElements.Should().BeLessThanOrEqualTo(34);
        }

        var texts = doc.Descendants().Where(e => e.Name.LocalName == "text").Select(e => e.Value).ToList();
        texts.Should().Contain(string.Concat(Enumerable.Repeat("é", 23)) + Ellipsis);
        texts.Should().Contain(string.Concat(Enumerable.Repeat(Flag, 27)) + Ellipsis);
    }

    [Fact]
    public void SocialCardSvg_replaces_lone_surrogates_and_drops_control_characters_instead_of_throwing()
    {
        var card = new SocialCardVisual(
            Title: "Broken \uD83D title\u0007 here",
            Subtitle: "tail \uDC00",
            Eyebrow: "EYE￾",
            SiteName: "Site\u0001",
            Specs: [("LABEL\u0000", "value \uD800")]);

        string svg = null!;
        var render = () => svg = SocialCardSvg.RenderSvg(card);
        render.Should().NotThrow();

        HasLoneSurrogate(svg).Should().BeFalse();
        var doc = XDocument.Parse(svg);
        doc.Root!.Attribute("aria-label")!.Value.Should().Be("Broken � title here");

        var texts = doc.Descendants().Where(e => e.Name.LocalName == "text").Select(e => e.Value).ToList();
        texts.Should().Contain("Broken � title here");
        texts.Should().Contain("tail �");
        texts.Should().Contain("EYE�");
        texts.Should().Contain("Site");
        texts.Should().Contain("LABEL");
        texts.Should().Contain("value �");
    }

    private static DefaultHttpContext NotModifiedContext(string etag)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Headers[HeaderNames.IfNoneMatch] = $"W/\"{etag}\"";
        return ctx;
    }

    private static KoanFeed MinimalFeed()
        => new(
            Id: "urn:koan:feed:cache",
            Title: "Cache",
            HomePageUrl: "https://example.test/",
            FeedUrl: "https://example.test/feed.xml",
            UpdatedAt: new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero),
            Items: [],
            AuthorName: "Koan");

    private static List<string> TextElements(string value)
    {
        var elements = new List<string>();
        var enumerator = StringInfo.GetTextElementEnumerator(value);
        while (enumerator.MoveNext())
        {
            elements.Add(enumerator.GetTextElement());
        }

        return elements;
    }

    private static string TakeElements(string value, int count)
        => string.Concat(TextElements(value).Take(count));

    private static bool HasLoneSurrogate(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
                continue;
            }

            if (char.IsSurrogate(value[i]))
            {
                return true;
            }
        }

        return false;
    }
}
