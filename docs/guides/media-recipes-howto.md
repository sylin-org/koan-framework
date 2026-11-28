---
type: GUIDE
domain: media
title: "Media Recipes How-To"
audience: [developers, architects, ai-agents]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: verified
  scope: direct pipeline, Entity source, named/config recipes, HTTP rendering, and inspection
related_guides:
  - ../reference/web/index.md
  - entity-capabilities-howto.md
related_adrs:
  - MEDIA-0004
  - MEDIA-0007
---

# Media recipes: from original to served result

This guide builds one useful path: store a media Entity, describe a business-named render, and let Koan serve it.
Stop after the direct pipeline if you do not need HTTP.

## 1. Install the useful layer

For a Koan web app with Data and Storage providers already selected:

```bash
dotnet add package Sylin.Koan.Media.Web
```

`Media.Web` brings `Media.Core` transitively.

## 2. Try one direct transform

```csharp
using Koan.Media.Abstractions.Recipes;
using Koan.Media.Core.Pipeline;

await using var source = File.OpenRead("photo.jpg");
await using var destination = File.Create("card.jpg");

var result = await source.AsMedia()
    .AutoOrient()
    .Resize(width: 320)
    .EncodeAs("jpeg", Quality.Web)
    .WriteToAsync(destination, ct);

Console.WriteLine($"{result.Format} {result.Width}x{result.Height}");
```

The chain is lazy until the terminal. The pipeline owns the source after materialization. Prefer
`WriteToAsync`; `ToBytesAsync` is the buffered compatibility terminal.

Useful intent verbs include:

- `Resize`, `ResizeFit`, and `ResizeCover`;
- `Crop`, `Shape`, `Position`, and `Background`;
- `Rotate`, `FlipHorizontal`, and `FlipVertical`;
- `Sample`, `Trim`, and the deliberately destructive `Freeze`;
- media/text overlays;
- `Strip`, `PreserveFormat`, `EncodeAs`, and `FlattenTo`.

## 3. Attach `MediaRef` / `BlobRef` properties or inherit `MediaEntity`

Any `Entity` can own zero, one, or many typed attachments directly using `BlobRef` (`Koan.Storage.Model`) or `MediaRef` (`Koan.Media`, which extends `BlobRef` with probed image `Width`/`Height` and `.Url(recipe?, ttl?)`) ([STOR-0012](../decisions/STOR-0012-owned-blobref-mediaref-auto-gc-and-multisource-media-routing.md)):

```csharp
using Koan.Data.Core.Model;
using Koan.Media;
using Koan.Storage.Model;

public class UserProfile : Entity
{
    public string DisplayName { get; set; } = "";
    public MediaRef? Avatar { get; set; }
    public BlobRef? ResumePdf { get; set; }
}

var profile = new UserProfile
{
    DisplayName = "Ada",
    Avatar = await MediaRef.Upload(stream, "avatar.jpg", "image/jpeg", ct: ct),
    ResumePdf = await BlobRef.Store(pdfStream, "resume.pdf", "application/pdf", ct: ct)
};
await profile.Save(ct);

Uri cardUrl = await profile.Avatar.Url("card", ct: ct);   // "/media/ref/{encodedKey}/card"
```

When the entity itself *is* the asset, inherit `MediaEntity`:

```csharp
using Koan.Media;

public class Photo : MediaEntity
{
    public string AlbumId { get; set; } = "";
}
```

Store bytes through the model:

```csharp
var photo = await Photo.Upload(stream, "original.jpg", "image/jpeg", ct: ct);
photo.AlbumId = album.Id;
await photo.Save(ct);
```

Use `Photo.Store(bytes, ...)` when content-addressed SHA-256 deduplication is the desired write meaning.
The `Stream` overload of `Store` currently buffers the complete source to compute the hash.

## 4. Name business render policy

<!-- validate -->
```csharp
using Koan.Media.Abstractions.Recipes;

public static class PhotoRecipes
{
    [MediaRecipe(
        "card",
        Description = "Catalog card: 320px JPEG",
        Version = 1,
        Mutators = MutatorKind.Dimensions | MutatorKind.Quality)]
    public static MediaRecipe Card() => MediaRecipe.New()
        .AutoOrient()
        .Resize(width: 320).Name("size").Primary()
        .EncodeAs("jpeg", Quality.Web)
        .Build();
}
```

Koan discovers the method automatically. Duplicate names, reserved shortcut collisions, invalid steps, and
formats without encoders fail host startup.

The recipe fingerprint changes with version or canonical steps. Persisted derivatives therefore rotate without
manual invalidation when the recipe meaning changes.

## 5. Compose HTTP serving

```csharp
using Koan.Core;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddKoan();

var app = builder.Build();
await app.RunAsync();
```

Try:

```text
GET /media/{photoId}
GET /media/{photoId}/card
GET /media/{photoId}/card?w=480&q=85
GET /media/{photoId}/webp
GET /media/source/{source}/{photoId}/card
GET /media/ref/{encodedKey}/card
```

Named recipes accept only their declared mutator classes. A format shortcut pins the output format; ordinary
named recipes may negotiate among their allowed/producible formats.

`MediaEntitySource<Photo>` resolves the source through the Entity data path before derivative lookup. Active
tenant and access restrictions therefore gate both a cold render and a stored warm result.

Register multiple `MediaEntity` types cleanly with `builder.Services.AddMediaSource<Photo>()` and
`builder.Services.AddMediaSource<Banner>()` — registrations accumulate in `IMediaSourceResolver` alongside
`MediaRefSource` without clobbering each other, serving both `/media/source/{source}/{id}[/{seed}]` and
`/media/ref/{key}[/{seed}]`.

For URL generation, `.Url(recipe?, ttl?)` calls `IStorageService.TryPresignRead` when no transform recipe
is requested and the storage provider advertises `StorageCaps.PresignedRead` (e.g., S3/MinIO); otherwise
(local disk or recipe transforms), it falls back cleanly to `/media/{id}[/{recipe}]` or
`/media/ref/{encodedKey}[/{recipe}]`.

## 6. Let operations override a recipe

```json
{
  "Koan": {
    "Media": {
      "Recipes": {
        "card": {
          "description": "Operations-owned card policy",
          "version": 2,
          "steps": [
            { "op": "resize", "width": 360, "name": "size", "primary": true },
            { "op": "encodeAs", "format": "webp", "quality": 78 }
          ],
          "mutators": ["dimensions", "quality"]
        }
      }
    }
  }
}
```

Configuration wins over code on a name collision. The registry monitors configuration reload. Generate the
canonical shape from a running app instead of hand-transcribing it:

```text
GET /media/recipes/card?as=appsettings
```

## 7. Inspect what actually won

```text
GET /media/recipes
GET /media/recipes/card
```

The same materialized catalog appears in Koan runtime facts with recipe source, version, fingerprint, steps,
mutators, and output posture. That gives developers, operators, reviewers, and coding agents one answer.

Rendered responses include ETag/cache semantics and `X-Koan-Media-*` diagnostics, including recipe identity,
fingerprint, formats, frame count, ignored parameters, and cache hit/miss posture where applicable.

## 8. Know the lifecycle and automatic garbage collection

The default Entity and `MediaRef` sources persist completed derivatives on first use. When a `StorageEntity`
or `MediaEntity` is removed (without `[SoftDelete]`), or when a `BlobRef` / `MediaRef` (or `IEnumerable<BlobRef>`)
property on any `Entity` is replaced or removed:

- `StorageBlobGcContributor` (`StorageModule`) automatically deletes orphaned physical blobs after transaction commit
  (`UncommittedScope.AfterCommit` with restored `KoanContextCarrierRegistry` and `StorageScope`, checking that no
  sibling row shares a content-addressed `Key`).
- `MediaDerivationGcContributor` (`MediaWebModule`) automatically removes associated `MediaDerivation` rows (and
  their derived blobs) after commit.

If upload latency or a first-request budget justifies explicit prewarming, call the pipeline or
`MaterializeAsync` from your own durable job. That is application-owned work today, not an effect of the recipe
declaration.

Other current limits:

- one bare `/media/{id}` route maps to the primary `IMediaSource` (use `/media/source/{source}/{id}` for additional sources and `/media/ref/{key}` for `MediaRef` properties);
- routes are fixed under `/media`;
- signed/content-addressed route forms on `/media` are not shipped (raw reads without recipes use `TryPresignRead` when the storage provider supports it).

For every option, route, and unsupported scenario, see the
[Media pillar reference](../reference/media/index.md).
