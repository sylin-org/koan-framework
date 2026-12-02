# Sylin.Koan.Web.OpenGraph — technical contract

## Composition ownership

`OpenGraphModule` binds `Koan:Web:OpenGraph`, creates one `SocialCardRegistry` instance in the application's
`IServiceCollection`, registers the renderer/shell cache, and contributes `OpenGraphPipelineContributor` at
`AfterAuthorization`. There is no manual activation path.

`SocialCards.For<T>` requires `KoanCompositionScope` and adds its registration to that host's registry. Application
resolver/selector closures therefore release with the host and cannot leak into a later composition.

## Request flow

1. pass through unless the request is an HTML `GET` outside `/api` and known asset extensions; a
   request routed to a controller action always passes through, whatever status it produces;
2. load the configured shell through `ShellCache`;
3. match declarations in registration order and extract the route token;
4. run the application's resolver for the token;
5. read what it found through `IEntityEndpointService<T, string>.GetById` for the request's principal, so the Entity's
   read gate, read constraint and hooks decide, and project the card from that read;
6. encode and truncate configured/entity values; and
7. replace the marker or insert before `</head>`, then short-circuit the navigation, with `Cache-Control: private` when
   the reader is signed in.

A resolver's null, a read that refuses and a read that finds nothing all receive the default card, so a card says
nothing of what exists beyond the reader's sight. Nothing is persisted (WEB-0083): the Entity's own read, with its
`[Cacheable]` acceleration where it declares it, is the only copy, so a card cannot outlive its Entity or its
visibility. A failure in the resolver, the read or a selector surfaces on the request.

The read runs outside any partition the resolver opened for itself: a resolver that reads a named partition finds its
row absent from this read, and the reader receives the default card.

## A handed card

`IOpenGraphCardRenderer.RenderHead(SocialCard, HttpRequest)` serves a server-rendered page (WEB-0085). It takes the card's
values, fills what is left out from the options, and returns the head block from the same rendering as step 6, for the page
to place in its own head. It reads no shell, matches no route, reads no Entity and does no I/O; it returns an empty string
when disabled. What the card says and who may see it are the caller's.

## SVG card rendering

`SocialCardSvg.RenderSvg(SocialCardVisual)` is a static, reflection-free renderer with no registration and no options;
the module, the registry and `CardImage` never call it (WEB-0097, amending WEB-0070's "renders no images"). It raises
`Width` and `Height` to at least 240 (no ceiling), scales layout offsets by the vertical factor and sizes by the smaller
of the two factors against 1200x630, and writes through `XmlWriter` (UTF-8, no BOM). One private sanitizer runs over
every caller string before it reaches the writer: it keeps well-formed surrogate pairs, drops C0 controls other than tab,
LF and CR, and replaces a lone surrogate, U+FFFE or U+FFFF with U+FFFD, so rendering does not throw on its input. Title
lines wrap at 34 text elements (3 lines), the subtitle at 68 (2 lines), spec labels cut at 24 and values at 28, with an
ellipsis; the first 4 specs are drawn. Counts and cuts use text elements (`StringInfo`, extended grapheme clusters), so
an emoji, a ZWJ sequence, a flag or a letter with its combining marks is never split. Colors are escaped, not validated.
`ServeSvg` answers `image/svg+xml; charset=utf-8` and short-circuits through `KoanConditionalGet.TryNotModified` when
given an ETag, with `Cache-Control: private, no-cache` on the `200` and the `304` unless the
`ServeSvg(context, card, etag, cacheControl)` overload passes another value (`KoanConditionalGet.PublicRevalidate` for
a card that is the same for every reader).

## Options

`Koan:Web:OpenGraph` owns enablement, `ShellPath`, `PlaceholderMarker`, site/default metadata, Twitter/title/canonical
toggles, locale, and title/description limits. The module reports effective enablement, shell posture, and declaration
count at startup.

## Runtime and hot path

Route declarations and lifecycle plans are compiled once per host. The request hot path iterates an immutable
copy-on-write registration list, runs one resolver and one keyed Entity read, and one shell string replacement.
`ShellCache` reloads when the shell file's timestamp changes.

## Unsupported

No routing/fallback ownership, rendering of the page itself, prerender, user-agent policy, distributed shell cache, CDN invalidation, oEmbed,
JSON-LD, sitemap generation, or guarantee that external crawlers honor emitted metadata is claimed.

Automatic injection runs at the post-authorization Web pipeline boundary and only for navigations no
controller route claimed. Controller endpoints retain their response and authorization semantics: a
controller result, including its errors and 404s, passes through untouched. Controllers may call
`IOpenGraphCardRenderer.RenderShellAsync(Request, ct)` after their business visibility checks; SPA
fallback navigation remains automatic. A card is read for the request's reader on every navigation: the resolver, then the Entity's read gate and
read constraint, the read `GET {id}` answers. A token nothing resolves and a row the reader may not read both receive
the default card. A selector still chooses what the card says, so keep its fields suited to everyone who may read the
row; a property-level `[Access]` does not reach a selector.
