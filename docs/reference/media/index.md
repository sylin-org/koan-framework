---
type: REFERENCE
domain: media
title: "Serve named media derivatives"
audience: [developers, architects, support-engineers, ai-agents]
last_updated: 2026-11-28
framework_version: v2.0.0
status: current
validation:
  date_last_tested: 2026-07-18
  status: verified
  scope: recipe discovery, configuration, startup facts, pipeline, Entity source, and HTTP rendering
---

# Serve named media derivatives

Koan Media turns a stored Entity original plus a named recipe into inspectable, on-demand HTTP rendering.
The application declares media meaning; Koan owns recipe discovery, validation, execution, negotiation, and
the controller.

## Shortest path

For a Koan web application that already has Data and Storage providers:

```bash
dotnet add package Sylin.Koan.Media.Web
```

```csharp
using Koan.Core;
using Koan.Media;
using Koan.Media.Abstractions.Recipes;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();

var app = builder.Build();
await app.RunAsync();

public class Photo : MediaEntity;

public static class PhotoRecipes
{
    [MediaRecipe("card", Description = "320px JPEG card")]
    public static MediaRecipe Card() => MediaRecipe.New()
        .Resize(width: 320)
        .EncodeAs("jpeg", Quality.Web)
        .Build();
}
```

The resulting useful surface is `GET /media/{photoId}/card`. The only concrete `MediaEntity` becomes the default
source; no application registration helper, rendering controller, or recipe loop is required.

## Package responsibilities

| Package | Owns |
|---|---|
| `Sylin.Koan.Media.Core` | `MediaEntity`, recipe contracts, recipe discovery/configuration, startup validation/facts, image engine |
| `Sylin.Koan.Media.Web` | Entity source, recipe controller, request bounds, format negotiation, HTTP diagnostics |

`Sylin.Koan.Media.Web` brings `Sylin.Koan.Media.Core` transitively. Applications still reference concrete Data
and Storage providers appropriate to their environment.

## Entity-backed originals and owned `MediaRef` properties

`MediaEntity` composes Koan Data and Storage for standalone media entities:

```csharp
var uploaded = await Photo.Upload(stream, "original.jpg", "image/jpeg", ct: ct);
var deduplicated = await Photo.Store(bytes, "original.jpg", "image/jpeg", ct: ct);
await using var original = await Photo.OpenRead(uploaded.Key, ct);
```

- `Upload` preserves the caller's storage name.
- `Store` uses a SHA-256 key and returns an existing Entity for identical content.
- the stream overload of `Store` currently buffers the complete source to hash it.
- tenancy, access, and storage placement come from the active Data/Storage axes, not from Media-specific
  controller code.

When an ordinary `Entity` owns images inline or in a collection (for example `Product.Thumbnail` or
`Product.Gallery`), embed `MediaRef` (`MediaRef : BlobRef`) instead of creating a separate `MediaEntity`:

```csharp
public class Product : Entity
{
    public MediaRef? Thumbnail { get; set; }
    public List<MediaRef> Gallery { get; set; } = [];
}

var image = await MediaRef.Upload(stream, "hero.png", "image/png", ct: ct); // probes Width & Height via SKCodec
Uri cardUrl = await image.Url("card", ct: ct);          // -> /media/ref/{key}/card
Uri rawUrl = await image.Url(ttl: TimeSpan.FromMinutes(10), ct: ct); // TryPresignRead or /media/ref/{key}
```

`MediaRef.Upload` (and `MediaRef.Upload<TOwner>`) probes image dimensions (`Width`, `Height`) from the
stream header via `SKCodec` before writing to storage. `.Url(recipe?, ttl?)` uses
`IStorageService.TryPresignRead` when no recipe is requested and the active storage provider supports
presigned URLs; otherwise it returns `/media/ref/{key}` or `/media/ref/{key}/{recipe}` (preserving
`?container=` when specified). See [STOR-0012](../../decisions/STOR-0012-owned-blobref-mediaref-auto-gc-and-multisource-media-routing.md).

## Recipes

A recipe method must be static, parameterless, and return `MediaRecipe` or `MediaRecipeBuilder`.
The two terminals are equivalent: `MediaRecipeBuilder` carries an implicit conversion to
`MediaRecipe` that calls `Build()`, so a method that omits `.Build()` materializes the same recipe —
fingerprints included. Pick one spelling per codebase.

```csharp
[MediaRecipe(
    "poster",
    Description = "800px WebP poster",
    Version = 2,
    Mutators = MutatorKind.Dimensions | MutatorKind.Quality)]
public static MediaRecipe Poster() => MediaRecipe.New()
    .AutoOrient()
    .Resize(width: 800).Name("size").Primary()
    .EncodeAs("webp", Quality.Web)
    .Build();
```

At host startup, Koan rejects duplicate names, reserved shortcut collisions, invalid step grammar, and output
formats without an encoder. Configuration replaces code when both declare the same recipe name.

### Configuration recipes

```json
{
  "Koan": {
    "Media": {
      "Recipes": {
        "card": {
          "description": "Configuration-owned 320px JPEG card",
          "version": 1,
          "steps": [
            { "op": "resize", "width": 320 },
            { "op": "encodeAs", "format": "jpeg", "quality": 80 }
          ],
          "mutators": ["dimensions", "quality"]
        }
      }
    }
  }
}
```

`GET /media/recipes/{name}?as=appsettings` emits this paste-ready shape. Configuration reload is monitored;
an invalid reload throws from the change callback rather than partially replacing the catalog.

## Pipeline

```csharp
await using var destination = File.Create("card.jpg");
var output = await source.AsMedia()
    .Apply(PhotoRecipes.Card())
    .WriteTo(destination, ct);
```

The pipeline is lazy until a terminal:

| Terminal | Meaning |
|---|---|
| `Probe` | inspect format, dimensions, frames, alpha, and metadata posture |
| `WriteTo` | write one output to a destination stream; preferred terminal |
| `ToBytes` | buffered compatibility terminal |
| `Materialize` | decode once and produce a configured bundle |

Canonical stages are orient, frame/sample, rotate, shape, size, overlay, metadata, and encode. Stage order is
stable regardless of declaration order. Limits apply from the source's header, before any pixel is allocated,
on non-seekable sources too. Direct Core callers pass their own limits; Web applies the ones below.

### What the engine reads and writes

| | Formats |
|---|---|
| Reads | JPEG, PNG, WebP, GIF, BMP, ICO, WBMP, and SVG (MEDIA-0006). An animated PNG reads as its first frame. |
| Writes | JPEG, PNG, WebP. Animation on WebP only. |
| Refuses | TIFF, TGA, and any decode that does not complete: partial images are never served. |

A recipe that pins no format keeps the source's. GIF becomes WebP, which keeps its animation; BMP, ICO and WBMP
become PNG. A `/media/{id}` request with no transform serves the stored bytes as they are.

Exif, XMP, IPTC and format text never survive a re-encode, and no setting keeps them. A color profile other than
sRGB does, unless a `Strip` step drops it, which converts the pixels to sRGB. The `strip` key takes `none`, `icc`,
and `all`.

Text overlays need a registered font (`AddKoanFont`) and shape any script the font covers; nothing falls back to
system fonts, which a container usually lacks. For the same reason an SVG `<text>` can draw nothing on such a host.

Cancellation applies between steps and frames, and while reading and writing; one native decode or encode call
runs to its end.

### Native code

The engine is SkiaSharp, with HarfBuzz for shaping. On a chiseled image use a single-file publish with
`IncludeNativeLibrariesForSelfExtract=true`, or copy `libSkiaSharp.so` and `libHarfBuzzSharp.so` beside the
binary. Carry `THIRD-PARTY-NOTICES.txt` from the `SkiaSharp.NativeAssets.Linux.NoDependencies` package in what you
distribute; it does not reach a publish output. NuGet audit does not cover the bundled codecs: watch them and bump
the version (see [MEDIA-0010](../../decisions/MEDIA-0010-media-engine-on-skiasharp.md)).

## HTTP routes

| Route | Result |
|---|---|
| `GET` / `HEAD /media/{id}` | original bytes (or headers) from the default/composite source (optional `?source=`) |
| `GET` / `HEAD /media/{id}/{seed}` | named recipe or format shortcut from the default/composite source (optional `?source=`) |
| `GET` / `HEAD /media/{id}/{seed}?w=...&q=...` | recipe plus allowlisted request overrides |
| `GET` / `HEAD /media/source/{source}/{id}` | original bytes (or headers) from a named `IMediaSource` registration |
| `GET` / `HEAD /media/source/{source}/{id}/{seed}` | named recipe or format shortcut from a named `IMediaSource` registration |
| `GET` / `HEAD /media/ref/{key}` | original bytes (or headers) for an owned `MediaRef` storage key (`?container=`) |
| `GET` / `HEAD /media/ref/{key}/{seed}` | named recipe or format shortcut for an owned `MediaRef` storage key (`?container=`) |
| `GET /media/recipes` | recipes, shortcuts, aliases, and ad-hoc grammar |
| `GET /media/recipes/{name}` | one canonical recipe |
| `GET /media/recipes/{name}?as=appsettings` | paste-ready configuration |

Recipe responses carry ETag/cache headers plus `X-Koan-Media-Recipe`, recipe fingerprint, source/output format,
frame count, ignored-parameter, and media-kind diagnostics where applicable. Negotiated responses emit
`Vary: Accept`; an explicit format shortcut pins the output.

## Web options

Under `Koan:Media:Web`:

| Option | Default | Meaning |
|---|---:|---|
| `MaxOutputEdge` | `4096` | largest requested output edge |
| `MaxSourceMegapixels` | `100` | source pixel limit; `0` disables |
| `MaxFrameCount` | `600` | source frame limit; `0` disables |
| `MaxSourceBytes` | `268435456` | source bytes one render buffers (256 MiB); `0` means the engine's ceiling of 1 GiB |
| `MaxOutputMegapixels` | `256` | pixels a render's frames may grow to, width × height × frames; `0` means the engine's ceiling of 512 |
| `MaxConcurrentRenders` | processor count, at least `2` | renders that run at once; a request that finds every slot busy is answered `429` with `Retry-After` rather than queued; `0` is no limit |
| `MaxDerivationsPerSource` | `64` | rendered variants one source keeps in the derivation cache; past it a variant is rendered and served but not stored, stored variants keep serving, and removing the source removes them; `0` is no cap |
| `StrictUnknownParams` | `false` | reject rather than report unknown query parameters |
| `AllowAdHoc` | `true` | allow query parameters without a recipe, and format shortcuts; when `false`, a shortcut is a 404 and only named recipes render |
| `DefaultCacheControl` | `public, max-age=3600, stale-while-revalidate=86400` | response cache policy |

Routes are currently fixed under `/media`.

### Raw storage controller

`StorageMediaController<TEntity>` (route `api/media`) serves raw bytes by storage key. Its response headers come from `StorageMediaOptions`, which Koan does not bind to
configuration: an application sets them in code, for example
`services.Configure<StorageMediaOptions>(o => o.Public = true)`, and without that the defaults below apply:

| Option | Default | Meaning |
|---|---:|---|
| `EnableCacheControl` | `true` | emit `Cache-Control` on raw-bytes responses |
| `Public` | `false` | cache visibility `public` instead of `private`. Raw-by-key bytes have no entity read context, so a shared cache stores them only when the application says its keys are public. A `TEntity` that declares a read restriction always answers `private`, whatever this says. |
| `MaxAge` | `1 hour` | `max-age` of the `Cache-Control` header |

### Limits

`MediaPipelineLimits` holds the pre-decode caps; zero on a field disables that check, `Unlimited` disables all, and
`Defaults` carries the values in the table above. `MaxOutputEdge` (default `4096`) rejects an SVG rasterize target whose
width or height passes it, whatever size the recipe named or the document declares; without it only the output
megapixel limit applies. Direct Core callers pass their own limits. `Koan.Media.Web` fills every field from
`Koan:Media:Web` when it builds a render, so `Koan:Media:Web:MaxOutputEdge` is the one setting for both the
request-parameter check (a requested edge over it is a 400) and the SVG rasterize cap. A source that exceeds a limit
is answered 400 with `X-Koan-Media-LimitExceeded` naming the limit.

`SvgValidator` rejects, never cleans, and its budgets are fixed constants, not options:

| Budget | Value |
|---|---:|
| source bytes | 5 MiB |
| document characters | 1,000,000 |
| element nesting depth | 32 |
| `feGaussianBlur` `stdDeviation` | 10 |
| `use` instances a document may expand to, counting every instance a reference chain multiplies in | 512 |
| `use` reference chain depth (a use that reaches an element holding uses, and so on) | 3 |

## Source and derivative behavior

Exactly one concrete `MediaEntity` is selected automatically for `/media/{id}`. When an application
owns multiple media Entity types, register each additively without clobbering earlier sources:

```csharp
builder.Services.AddMediaSource<Photo>();           // source name "Photo"
builder.Services.AddMediaSource<Avatar>("avatars"); // explicit source name "avatars"
```

`IMediaSourceResolver` resolves sources by explicit name or `MediaEntity` CLR type for
`/media/source/{source}/{id}[/{seed}]` (and `?source=`), while the composite `IMediaSource` queries
registered sources in order for bare `/media/{id}` routes. Multiple `MediaEntity` candidates without
`AddMediaSource<T>()` fail host startup with a corrective message; `MediaRef` routes under
`/media/ref/{key}` resolve through `MediaRefSource` automatically. `MediaEntitySource<TEntity>`
resolves through `Data<TEntity, string>.Get` before derivative lookup, so warm results cannot bypass
active tenant or access filters.

The default source persists completed derivatives as separate framework-owned `MediaDerivation` records keyed
by source id and recipe fingerprint. `MediaDerivationGcContributor` automatically reclaims orphaned
`MediaDerivation` records post-commit (deferred through `EntityContext.UncommittedScope` when inside a
hold or transaction) whenever a non-`[SoftDelete]` `MediaEntity` is removed or when `MediaRef` properties
on an `Entity` are replaced or removed; deleting those `MediaDerivation` records triggers
`StorageBlobGcContributor` to delete the derived physical blobs. Soft-deleted entities preserve their
derivatives until physical purge. Persistence of derivatives remains best-effort; a custom `IMediaSource`
that declines derivative storage renders on every request.

## Startup and inspection

`AddKoan()` materializes recipes before host startup completes. The shared fact envelope reports:

- recipe and producible-shortcut counts;
- each recipe's code/config source, version, fingerprint, and step count; and
- accepted mutators and output-format posture; and
- the discovered/default media-source posture.

The same facts are available to startup reporting, well-known/operator projections, and agent-facing inspection.
The HTTP recipe endpoints read the same registry.

## Unsupported today

- upload-time or scheduled prewarming;
- HMAC-signed or content-addressed `/media/{id}@{hash}` Media routes (raw `MediaRef.Url()` presigns via `IStorageService.TryPresignRead` only when the storage provider supports it);
- configurable route prefixes; and
- a generic scalar/set/stream Entity Media facet.

## Evidence

For a task-oriented path from a direct transform to an Entity-backed HTTP recipe, use
[Media recipes](../../guides/media-recipes-howto.md).

- Media Core suite: recipe grammar, pipeline, formats, negotiation, limits, derivation behavior, and errors.
- Media Web hosted suite: 7/7 for automatic/explicit/ambiguous source selection, Entity access gating, persisted
  derivative round-trip, code/config recipe startup facts, and invalid-configuration boot failure.
- Maintained photo sample: one original Entity, named on-demand recipes, HTTP serving, direct in-process rendering,
  and explicit targeted deletion cleanup.

See [R07-17](../../initiatives/koan-v1/work-items/r07/R07-17-media-recipe-truthfulness.md) for the current semantic
election and lifecycle boundary.
