---
id: WEB-0097
slug: conditional-get-markdown-syndication-svg-cards-and-command-filters
type: ARCHITECTURE
domain: web
audience: [developers, architects, ai-agents]
status: current
date: 2026-12-02
last_updated: 2026-12-02
framework_version: v2.3.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: accepted decision record for the Koan v2.3 Web helpers (commit 7fba8b599) and dogfood #51 (commit c7a7972f2); read against KoanConditionalGet.cs, KoanContentNegotiation.cs, KoanSyndication.cs, SocialCardSvg.cs, CommandEndpointRegistry.cs, ConditionalETagMarkdownAndSyndicationSpec and CommandEndpointAndWritesAccessSpec
title: Ship weak-ETag conditional GET, Markdown negotiation, Atom/JSONFeed syndication and SVG social cards as static Web helpers, and forward [Command] record filters to the projected action
related:
  - WEB-0070
  - WEB-0085
  - WEB-0091
  - WEB-0093
  - DATA-0177
  - ARCH-0146
  - ARCH-0150
---

# WEB-0097: Ship weak-ETag conditional GET, Markdown negotiation, Atom/JSONFeed syndication and SVG social cards as static Web helpers, and forward [Command] record filters to the projected action

> **Status: accepted on 2026-12-02** for Koan v2.3 (commit `7fba8b599`, Web portion) and dogfood `#51`
> (commit `c7a7972f2`). This record also states honestly where the shipped helpers stop short; see
> [Known limits and follow-ups](#known-limits-and-follow-ups).

## Context

Content-shaped Koan applications (a blog, a release stream, a public notebook) kept writing the same four
pieces of HTTP plumbing in their own controllers:

1. **A `304` that survives a proxy.** A reverse proxy or CDN that compresses a response downgrades its strong
   `ETag` `"v2"` to `W/"v2"`. A controller that compares `If-None-Match` to its tag by string equality then
   never answers `304`, so every revalidation transfers the whole body. Koan already has three private,
   divergent copies of this check: `MediaController` (weak comparison through ASP.NET's
   `EntityTagHeaderValue.Compare`), `AnalyticsController` (a substring match) and none at all on
   `EntityController`, which stamps a strong `ETag` from a `[Version]` member for `If-Match` writes but never
   answers `If-None-Match` with `304`.
2. **A page an agent can read.** Agents prefer `text/markdown` over HTML. Applications wanted
   `/posts/hello.md` and `Accept: text/markdown` to reach the same action as the HTML page.
3. **A feed.** Atom 1.0 and JSONFeed 1.1 documents, escaped correctly, without reflection.
4. **A share image.** A dependency-free social card image, where `Koan.Web.OpenGraph` so far only composed
   `og:image` URLs and left rendering to `Koan.Media` (WEB-0070).

Separately, dogfood `#51` found that a custom MVC filter attribute placed on a `[Command]` record (DATA-0177)
never ran. `CommandEndpointConvention` copied every record attribute into the projected selector's
`EndpointMetadata`, which is what endpoint-routing middleware reads, but MVC builds its filter pipeline from
`ActionModel.Filters`, so an `ActionFilterAttribute` guard on the record was silently skipped and the command
ran unguarded.

## Decision

### 1. `KoanConditionalGet` (`Koan.Web.Http`, package `Sylin.Koan.Web`)

```csharp
public static class KoanConditionalGet
{
    public const string DefaultCacheControl = "private, no-cache";                  // was "public, max-age=0, must-revalidate" until 2026-12-02
    public const string PublicRevalidate = "public, max-age=0, must-revalidate";    // added 2026-12-02
    public static string NormalizeETag(string etag);
    public static bool MatchesIfNoneMatch(HttpRequest request, string etag);
    public static bool MatchesIfNoneMatch(string? ifNoneMatchHeader, string etag);
    public static IResult? TryNotModified(HttpContext context, string etag, string? cacheControl = DefaultCacheControl);
}
```

```csharp
[HttpGet("{slug}")]
public async Task<IResult> Get(string slug, CancellationToken ct)
{
    var post = await Post.Get(slug, ct);
    if (post is null) return Results.NotFound();
    return KoanConditionalGet.TryNotModified(HttpContext, $"post-{post.Version}")
        ?? Results.Content(post.Html, "text/html; charset=utf-8");
}
```

- `NormalizeETag` returns an already quoted tag or an already well-formed `W/"..."` tag unchanged, and
  otherwise strips stray quotes and wraps the value: `abc-v2` becomes `"abc-v2"`. A blank value throws.
- `MatchesIfNoneMatch` applies the RFC 9110 §8.8.3.2 weak comparison (RFC 9110 obsoletes RFC 7232): it strips
  `W/` from both sides and compares the quoted opaque tags ordinally. It walks every `If-None-Match` header
  value, splits each on commas outside quotes (an entity tag may contain a comma), skips empty members, and
  treats a `*` member as a match. A member that is not a quoted tag never matches.
- `TryNotModified` writes the normalized `ETag` and, unless `cacheControl` is null or blank, `Cache-Control`
  onto the response **before** deciding, so both the `304` and the caller's `200` carry them. It returns
  `Results.StatusCode(304)` on a match and `null` otherwise.

### 2. `KoanContentNegotiation` and `KoanRepresentation` (`Koan.Web.Http`)

```csharp
public enum KoanRepresentation { Html, Json, Markdown }

public static class KoanContentNegotiation
{
    public static (string CleanSlug, KoanRepresentation Format) Resolve(HttpRequest request, string? routeSlug = null);
    public static IResult Markdown(string markdown, string? etag = null, HttpContext? context = null);
}
```

```csharp
[HttpGet("/posts/{slug}")]
public async Task<IResult> Show(string slug, CancellationToken ct)
{
    var (clean, format) = KoanContentNegotiation.Resolve(Request, slug);
    var post = await Post.Get(clean, ct);
    if (post is null) return Results.NotFound();
    return format == KoanRepresentation.Markdown
        ? KoanContentNegotiation.Markdown(post.Markdown, etag: $"post-{post.Version}-md", HttpContext)
        : Results.Content(post.Html, "text/html; charset=utf-8");
}
```

- `Resolve` lets a `.md`, `.json` or `.html` suffix on `routeSlug` (case-insensitive) win and returns the slug
  without it. Otherwise it parses `Accept` with `MediaTypeHeaderValue.TryParseList`, skips `q=0` entries, keeps
  the best quality per representation (`text/markdown` or `text/x-markdown`; `application/json`; `text/html` or
  `application/xhtml+xml`), and breaks a quality tie by position in the header. Markdown wins when it is at
  least as preferred as HTML, unless JSON is strictly preferred over it; JSON wins when strictly preferred over
  HTML. Everything else, including a missing or unparseable header and `*/*`, answers `Html`.
- `Markdown` answers `200` `text/markdown; charset=utf-8` and appends `Vary: Accept` unless `Vary` already
  names `Accept` or `*`. Given an `etag` it runs `KoanConditionalGet.TryNotModified`, so it may answer `304`
  (which keeps the `Vary`). With `context` it decides at call time; without, when the result executes.

### 3. `KoanSyndication`, `KoanFeed`, `KoanFeedItem` (`Koan.Web.Syndication`)

```csharp
public sealed record KoanFeed(string Id, string Title, string HomePageUrl, string FeedUrl, DateTimeOffset UpdatedAt,
    IReadOnlyList<KoanFeedItem> Items, string? Description = null, string? AuthorName = null);

public sealed record KoanFeedItem(string Id, string Title, string Url, DateTimeOffset PublishedAt,
    DateTimeOffset? UpdatedAt = null, string? Summary = null, string? ContentHtml = null, string? ContentText = null,
    string? ImageUrl = null, IReadOnlyList<string>? Tags = null);

public static class KoanSyndication
{
    public static string ToAtomXml(KoanFeed feed);
    public static string ToJsonFeed(KoanFeed feed);
    public static IResult ServeAtom(HttpContext context, KoanFeed feed, string? etag = null);
    public static IResult ServeJsonFeed(HttpContext context, KoanFeed feed, string? etag = null);
}
```

- Atom is written with `XmlWriter` (UTF-8, no BOM, indented): feed `id`, `title`, `updated`, `link rel="alternate"`
  and `rel="self"` when their URLs are non-blank, `subtitle` from `Description`, one feed `author` from
  `AuthorName`. Each entry writes `id`, `title`, `link rel="alternate"`, `published`, `updated` (`UpdatedAt`, else
  `PublishedAt`), `summary`, one `content` (`type="html"` from `ContentHtml`, else `type="text"` from
  `ContentText`), `link rel="enclosure"` from `ImageUrl`, and a `category term` per non-blank tag. Characters XML
  cannot carry are stripped first; `XmlWriter` escapes the rest.
- JSONFeed 1.1 is written with `Utf8JsonWriter`: `version`, `title`, `home_page_url`, `feed_url`, `description`,
  `authors: [{ name }]`, and `items` with `id`, `url`, `title`, `content_html`, `content_text` (both when both are
  set), `summary`, `image`, `date_published`, `date_modified` and `tags`.
- Timestamps are converted to UTC and written with the round-trip `"O"` format, which is valid RFC 3339.
- `ServeAtom` answers `application/atom+xml; charset=utf-8`, `ServeJsonFeed` `application/feed+json; charset=utf-8`;
  both short-circuit through `TryNotModified` when given an `etag`.

### 4. `SocialCardSvg` and `SocialCardVisual` (`Koan.Web.OpenGraph`)

```csharp
public sealed record SocialCardVisual(string Title, string? Subtitle = null, string? Eyebrow = null, string? SiteName = null,
    IReadOnlyList<(string Label, string Value)>? Specs = null, string AccentColor = "#e5a93c",
    string BackgroundColor = "#0b0c0d", string BorderColor = "#23262a", string InkColor = "#e4e2dc",
    int Width = 1200, int Height = 630);

public static class SocialCardSvg
{
    public static string RenderSvg(SocialCardVisual card);
    public static IResult ServeSvg(HttpContext context, SocialCardVisual card, string? etag = null);
}
```

`RenderSvg` writes one `<svg>` with `XmlWriter`: a hairline frame, an accent bar, a header line with the
eyebrow (left) and site name (right), the title wrapped to at most 3 lines of 34 characters, the subtitle to at
most 2 lines of 68, and a bottom band of at most 4 spec cells (label cut to 24 characters, value to 28), with
`role="img"` and `aria-label` set to the title. Width and height are raised to at least 240; layout and font sizes
scale from the 1200x630 design. The output depends only on its input. `ServeSvg` answers
`image/svg+xml; charset=utf-8` with the same optional conditional short-circuit.

**This amends WEB-0070**, which said the OpenGraph pillar renders no images. It still renders none on its own:
`SocialCards.For<T>` and `CardImage` are unchanged and never call `SocialCardSvg`. An application that wants an
SVG card maps its own route and points a card at it with `CardImage.Url(...)`.

### 5. A `[Command]` record's filters run on its endpoint (dogfood `#51`)

After the authorization filters it already adds, `CommandEndpointConvention.Apply` now adds every attribute on
the command type (read with `GetCustomAttributes(inherit: true)`) that implements `IFilterMetadata` to the
projected `Execute` action's `Filters`, except one that also implements `IAllowAnonymous`, and skips one the
list already contains:

```csharp
[Command("POST /api/test-filtered-cmd")]
[HeaderGuard]                                   // an ActionFilterAttribute
public sealed record FilteredTestCommand(string Message) : ICommand<FilteredTestResult> { ... }
```

`IFilterFactory` attributes (`[ServiceFilter]`, `[TypeFilter]`, `[ResponseCache]`, `[RequestSizeLimit]`) and
MVC's own filter attributes (`[Produces]`, `[Consumes]`, `[ProducesResponseType]`) are `IFilterMetadata` too, so
they now take effect on a command endpoint as they would on a controller action.

## Ownership

**None of the four helpers is composed by `AddKoan()`.** They are public static utilities an application calls
from its own action. No `KoanModule` registers them, no `Koan:Web` option configures them, no startup fact reports
them, and no Koan route uses them: `EntityController`, `MediaController` and `AnalyticsController` keep their own
ETag handling. CLAUDE.md asks Koan to prefer standard .NET concepts before a Koan-specific part, and lets pillars
own semantic policy. Measured against that:

- **Conditional GET is the weakest case.** ASP.NET Core already parses and compares entity tags
  (`Microsoft.Net.Http.Headers.EntityTagHeaderValue.TryParseList` and `Compare(other, useStrongComparison: false)`,
  which `MediaController` uses), and its output-caching and static-file middleware already answer `304` for what
  they serve. The tokenizer in `KoanConditionalGet` re-implements that parser. What justifies a Koan owner is the
  one-call `TryNotModified` and the chance to give Koan **one** conditional-read rule. That is only earned once
  `EntityController` (for `[Version]` entities), `MediaController` and `AnalyticsController` consume it. Until
  then it is a fourth copy. The follow-up is to rebase it on `EntityTagHeaderValue` and make it the shared owner.
- **Markdown negotiation duplicates an MVC idiom.** MVC answers the same need with output formatters,
  `RespectBrowserAcceptHeader`, and `[FormatFilter]` with `FormatterMappings.SetMediaTypeMappingForFormat("md", ...)`.
  The helper is justified for actions that return `IResult` and for one agent-oriented rule (Markdown beats HTML
  on a tie), but it is an alternative to that idiom, not a pillar policy.
- **Syndication is a justified leaf.** `System.ServiceModel.Syndication` writes Atom and RSS but has no JSONFeed
  writer, and it is an extra package whose trimming behavior Koan has not assessed. Two small reflection-free
  writers are a reasonable trade. They take a plain feed model, not an Entity, so the application maps its rows.
  Living in the core `Koan.Web` package means every Web host carries them; a leaf package would be the cleaner
  owner if they grow.
- **The SVG card belongs with OpenGraph, but it changes that package's boundary.** It is dependency-free and
  reflection-free, so it adds none of the `Koan.Media` or ImageSharp references WEB-0070 kept out of the pillar.
  The cost is that `Koan.Web.OpenGraph`
  no longer only composes URLs, so its README, TECHNICAL contract and WEB-0070 have to say so (done for the
  package docs; WEB-0070 stays as dated and this record amends it).
- **The `#51` fix is squarely Koan's.** `CommandEndpointConvention` owns the projected action, so it owns
  carrying the record's MVC filters onto it. This is the standard ASP.NET filter pipeline, not a Koan mechanism.

## Semantics and correctness review

The following was checked by reading the code. Severity is for an application that uses the helper as
documented.

- **Escaping and injection.** Every feed and card value reaches the output through `XmlWriter.WriteString`,
  `WriteElementString` or `WriteAttributeString`, which escape `<`, `&`, `"` and friends in text and attributes.
  `ConditionalETagMarkdownAndSyndicationSpec` proves a `<script>` title stays text in the SVG. Characters XML
  forbids are stripped before writing, keeping valid surrogate pairs, so `XmlWriter` does not throw on them. The
  JSON writer escapes by default. Two things stay with the application: `ContentHtml` is passed through as the
  author's HTML (escaped once for Atom's `type="html"`, unescaped in JSONFeed), so the application sanitizes it;
  and link values are not validated as URLs, so a `javascript:` URL is written as given.
- **Weak comparison and lists.** Correct for `W/` on either side, comma-separated lists, commas inside quotes,
  repeated header lines and `*`. `*` matches whenever the helper is called, which is right because it is only
  called when a current representation exists. The helper does not look at the request method: RFC 9110 §13.1.2
  says a matching `If-None-Match` on a method other than `GET` or `HEAD` answers `412`, not `304`.
- **Shared caches and `public`.** As shipped, `DefaultCacheControl` was `public, max-age=0, must-revalidate`. RFC
  9111 §3.5 lets a shared cache store a response to a request carrying `Authorization` when it says `public`. If the
  ETag does not vary by reader, a proxy can revalidate one reader's stored copy, get a `304` and serve it to another.
  Resolved 2026-12-02: the default is now `private, no-cache` and `public` is the explicit `PublicRevalidate` choice
  (see [Known limits and follow-ups](#known-limits-and-follow-ups)).
- **`Vary` on negotiation.** Only `Markdown()` appends `Vary: Accept`. `Resolve` adds nothing, and the
  `EnsureVaryAccept` helper is `internal`. When the HTML or JSON representation of the same URL leaves `Vary`
  off, a shared cache that stored it serves it to a client asking for Markdown. Each representation also needs its
  own ETag (for example a `-md` suffix, as `MediaController` adds `raw`), or one representation's `304` validates
  another's stored body.
- **Dates.** UTC, `"O"` format (`2026-12-02T13:00:00.0000000+00:00`). Valid RFC 3339 for both formats.
- **Atom and JSONFeed required fields.** Atom always writes the required `id`, `title` and `updated` on the feed
  and each entry, but RFC 4287 §4.1.1 also requires an `author` on the feed or on every entry, and entries never
  carry one. A feed without `AuthorName` is invalid Atom. An entry with no `Url` and no content also breaks the
  rule that it carries `content` or a `rel="alternate"` link. JSONFeed 1.1 requires `content_html` or
  `content_text` on each item, and the writer emits neither when both are null. Neither writer refuses these
  feeds.
- **SVG text measurement.** Wrapping counts characters (text elements since 2026-12-02; UTF-16 code units as
  shipped), not rendered width. Wide glyphs (CJK, `W`, `M`)
  overflow the frame. A word longer than a line is cut and ellipsized, not broken across lines, so an unspaced CJK
  title becomes one cut line. Four spec cells give each value about 280px at 22px, so a 28-character value can
  run into its neighbour. The eyebrow and site name are never cut and can collide. Fonts are system stacks, so the
  same bytes rasterize differently by platform.
- **`[Command]` filter order.** MVC runs filters by stage (authorization, resource, action, exception, result),
  then by `Order`, then by scope. A forwarded `ActionFilterAttribute` therefore always runs after
  `AuthorizeFilter` and after Koan's `GateFilter` (ARCH-0146), both of which are authorization filters. That is
  the sound order: a guard filter never sees a request the gate refused. Two caveats apply. A forwarded
  **authorization** filter shares the action scope and default `Order` with `AuthorizeFilter` and `GateFilter`,
  and its place among them follows list order, which Koan does not pin. `[AllowAnonymous]` adds an
  `AllowAnonymousFilter`, which only stands down `AuthorizeFilter`, so forwarded custom filters still run on an
  anonymous command (which is what a guard wants). The `IAllowAnonymous` exclusion is defensive: ASP.NET's
  `AllowAnonymousAttribute` is not `IFilterMetadata`, so it only matters for a custom attribute that is both.
  `Filters.Contains` uses `Attribute.Equals`, which compares field values, so two identical instances of an
  `AllowMultiple` filter attribute collapse to one.

## Consequences

- **Positive:** One call answers a proxy-downgraded `If-None-Match` with `304`, serves an agent Markdown with
  `Vary: Accept`, writes an escaped Atom or JSONFeed document, or draws a share card, with no reflection and no new
  package dependency.
- **Positive:** A `[Command]` record's MVC filter attributes now run on its endpoint. Before `#51` a guard
  attribute on a record was ignored without a warning, so the endpoint ran unguarded. That gap is closed.
- **Neutral:** Every helper is opt-in and additive. No existing route changes behavior; `EntityController`
  still answers `If-Match` writes only.
- **Neutral / behavior change:** A `[Command]` record that already carried `[Produces]`, `[Consumes]`,
  `[ResponseCache]` or `[ProducesResponseType]` now has them applied as filters. That can change its response
  content type or caching headers.
- **Negative:** `KoanConditionalGet` is a fourth conditional-GET implementation until the existing three are
  folded into it. `Koan.Web.OpenGraph` now renders images, against WEB-0070's original boundary.

## Known limits and follow-ups

| # | Where | Severity | Finding | Follow-up |
| --- | --- | --- | --- | --- |
| 3 | `KoanContentNegotiation.cs:29`, `:140` | Medium | `Resolve` sets no `Vary: Accept` and `EnsureVaryAccept` is internal, so the HTML or JSON representation of a negotiated URL is cacheable without `Vary`. | Have `Resolve` stamp `Vary: Accept` when it negotiated from `Accept`, or make `EnsureVaryAccept` public. |
| 4 | `OpenGraph` boundary | Medium (docs/design) | Facebook, X and LinkedIn do not accept SVG for `og:image`. A card from `SocialCardSvg` is for browsers, in-app previews and documents, not a crawler's share image. | Document (done); a raster path stays with `Koan.Media`. |
| 5 | `KoanSyndication.cs:96`, `:208` | Low | Atom without `AuthorName` lacks the required author; an entry with neither `Url` nor content lacks content or an alternate link. | Refuse, or default the author from the feed title. |
| 6 | `KoanSyndication.cs:283` | Low | A JSONFeed item with neither `ContentHtml` nor `ContentText` is invalid JSONFeed 1.1. Atom prefers HTML while JSONFeed emits both, so the two formats can differ. | Require one content field; align the two writers. |
| 7 | `KoanSyndication.cs:271` | Low | The JSON writer is not run through the XML sanitizer. A lone surrogate in input is expected to make `Utf8JsonWriter` throw (not covered by a spec), where Atom strips it. | Sanitize both paths alike. |
| 8 | `KoanSyndication.cs:245` | Low | The `rel="enclosure"` image link has no `type`, so readers guess the media type. | Accept an image media type. |
| 9 | `KoanConditionalGet.cs:136` | Low | `TryNotModified` answers `304` for any method; RFC 9110 requires `412` outside `GET` or `HEAD`. | Check `HttpMethods.IsGet` / `IsHead`. |
| 10 | `KoanConditionalGet.cs:28` | Low | A quoted value with inner quotes (`"a"b"`) is returned as-is, which is not a valid entity tag. | Validate through `EntityTagHeaderValue`. |
| 11 | `KoanContentNegotiation.cs:76` | Low | `*/*`, `text/*` and `application/*+json` never select Markdown or JSON; a client sending only `*/*` (curl's default) gets HTML. By design, but undocumented in code. | Document. |
| 12 | `SocialCardSvg.cs:93`, `:128`, `:133`, `:186` | Low | Character-count wrapping overflows with wide glyphs; eyebrow and site name are never cut; spec values can overflow a 4-cell band. | Width-aware estimates per script; cut the header pair. |
| 13 | `SocialCardSvg.cs:49` | Low | Width and height have a floor (240) but no ceiling. A size taken from a query string can request a very large document. | Clamp to a sane maximum. |
| 14 | `SocialCardSvg.cs:88` | Low | Colors are escaped but not validated, so any text, including `url(...)`, lands in `fill`. | Accept hex or named colors only. |
| 15 | `CommandEndpointRegistry.cs:217` | Low | A forwarded custom authorization filter's place relative to `AuthorizeFilter` and `GateFilter` follows list order, which nothing pins or proves. | Pin it with an `Order` rule or a spec. |
| 16 | Specs | Low | `ConditionalETagMarkdownAndSyndicationSpec` drives the helpers through `DefaultHttpContext`, not a real `AddKoan()` host, and does not cover `HEAD`, non-`GET` methods, `Vary` on HTML or Atom validity without an author. Acceptable for static helpers, but the gaps above are untested. | Extend the spec. |

Rows 1 and 2 were resolved on 2026-12-02; see below. The remaining rows keep their numbers.

### Resolved 2026-12-02

- **1. SVG cuts split surrogate pairs (`SocialCardSvg.cs`).** Title and subtitle wrapping, the last-line ellipsis and
  spec `Truncate` now count and cut text elements (`StringInfo`, extended grapheme clusters), so an emoji, a ZWJ
  sequence, a flag or a letter with combining marks is never split. The private sanitizer every caller string passes
  through before `XmlWriter` now keeps well-formed surrogate pairs, drops C0 controls other than tab, LF and CR, and
  replaces a lone surrogate, U+FFFE or U+FFFF with U+FFFD, so `RenderSvg` does not throw on its input.
- **2. `public` default (`KoanConditionalGet.cs`).** `DefaultCacheControl` is now `private, no-cache`: every reuse
  revalidates and no shared cache stores the response. The old value is the named constant
  `KoanConditionalGet.PublicRevalidate`, which a caller passes on purpose. `KoanContentNegotiation.Markdown`,
  `KoanSyndication.ServeAtom` / `ServeJsonFeed` and `SocialCardSvg.ServeSvg` keep their signatures (which use the
  default) and gain an overload with a trailing `string? cacheControl`, so `public` stays reachable. The `200` and the
  `304` carry the same value because `TryNotModified` stamps it before deciding. Because C# bakes optional-parameter
  defaults into the call site, code compiled against the earlier package keeps sending the old value until it is
  rebuilt.
- Evidence: `ConditionalETagMarkdownAndSyndicationSpec`
  (`ConditionalGet_defaults_to_private_no_cache_on_200_and_304_for_every_helper`,
  `ConditionalGet_honours_an_explicit_public_revalidate_choice_on_200_and_304`,
  `SocialCardSvg_cuts_emoji_titles_and_specs_on_grapheme_boundaries_and_stays_well_formed`,
  `SocialCardSvg_replaces_lone_surrogates_and_drops_control_characters_instead_of_throwing`).

## Evidence

- `tests/Suites/Web/Koan.Web.WellKnown.Tests/ConditionalETagMarkdownAndSyndicationSpec.cs`: weak and list
  matching, `*`, normalization, `304` with `ETag` and default `Cache-Control`; `.md`/`.json`/`.html` suffixes and
  `Accept` ranking; `Markdown` `200`/`304` with `Vary: Accept`; Atom root, escaped title and one entry; JSONFeed
  version and item id; SVG escaping, size, `viewBox`, the 240 floor and the 4-cell cap.
- `tests/Suites/Web/Koan.Web.WellKnown.Tests/CommandEndpointAndWritesAccessSpec.cs`
  (`Command_endpoint_forwards_custom_action_filter_attributes_from_command_record`): through a real host, a
  `[HeaderGuard]` record answers `403` without the header and does not run, then answers `200` with the
  filter's response header and runs once.

## Coalescence

- **Owners:** `Koan.Web` (`KoanConditionalGet`, `KoanContentNegotiation`, `KoanSyndication`,
  `CommandEndpointConvention`); `Koan.Web.OpenGraph` (`SocialCardSvg`).
- **Guidance:** [Koan.Web README](../../src/Koan.Web/README.md#conditional-reads-markdown-and-feeds),
  [Koan.Web technical reference](../../src/Koan.Web/TECHNICAL.md),
  [Expose Entities through HTTP](../reference/web/index.md#project-commands-directly-command),
  [OpenGraph guide](../guides/opengraph-howto.md#an-svg-card-image) and the
  [OpenGraph package README](../../src/Koan.Web.OpenGraph/README.md).
