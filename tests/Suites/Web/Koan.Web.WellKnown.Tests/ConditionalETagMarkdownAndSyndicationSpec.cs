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
        hitCtx.Response.Headers.CacheControl.ToString().Should().Be("public, max-age=0, must-revalidate");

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
}
