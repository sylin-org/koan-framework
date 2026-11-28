using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Koan.AI;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Sources;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Core.Json;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Jobs;
using Koan.Mcp;
using Koan.Media;
using Koan.Media.Core.Extensions;
using Koan.Media.Core.Pipeline;
using Koan.Storage.Model;
using Koan.Tenancy;
using Koan.Web.Sse;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;

namespace SnapVault.Domain;

public record PhotoFact([property: Description("Lowercase fact key")] string Key, [property: Description("Concrete lowercase values")] IReadOnlyList<string> Values);

[Prompt("Analyze the image clearly and concisely. Return concrete tags, a single-sentence description, mood, detected objects, dominant colors, and lowercase structured facts.")]
public record PhotoCritique(
    [property: Description("Single concise sentence (20-60 words)")] string Description,
    [property: Description("6-10 lowercase hyphenated keywords")] IReadOnlyList<string> Tags,
    [property: Description("Overall mood or atmosphere")] string Mood,
    [property: Description("Distinct visible subjects or objects")] IReadOnlyList<string> DetectedObjects,
    [property: Description("Dominant colors")] IReadOnlyList<string> DominantColors,
    [property: Description("Structured lowercase facts")] IReadOnlyList<PhotoFact> Facts);

[Prompt("Select the single best analysis style id from the candidates for this photo.")]
public record StylePick(string StyleId);

[Prompt("Artistic editorial restyle of {FileName}: {AiSummary}"), Mcp("Restyle a studio photo using image generation", Name = "photo_restyle")]
public class PhotoRestyle : AiImage<PhotoAsset>;

public record FactField(string Key, string[] Examples, bool Mandatory = false);
public record PhotoContext(string PhotoId, int Width, int Height, double AspectRatio, string? CameraModel, DateTime? CapturedAt);
public record AnalysisStyleDefinition(string Id, string Label, string Icon, string Description, int Priority);

public static class AnalysisCatalog
{
    private const string ResourceName = "SnapVault.Resources.analysis-catalog.json";
    private record CatalogPayload(List<FactField> Fields, List<AnalysisStyle> Styles);

    private static readonly Lazy<CatalogPayload> Catalog = new(() =>
    {
        using var s = typeof(AnalysisCatalog).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Missing {ResourceName}");
        return JsonSerializer.Deserialize<CatalogPayload>(s, KoanJson.WireOptions)
            ?? throw new InvalidOperationException($"Invalid {ResourceName}");
    });

    public static async Task SeedDefaultStyles(ILogger logger, CancellationToken ct = default)
    {
        if (await AnalysisStyle.Count.Exact(ct) > 0) return;
        await AnalysisStyle.UpsertMany(Catalog.Value.Styles, ct);
        logger.LogInformation("Seeded {Count} default analysis styles", Catalog.Value.Styles.Count);
    }

    public static async Task<IReadOnlyList<AnalysisStyleDefinition>> GetActiveDefinitions(CancellationToken ct = default)
        => await AnalysisStyle
            .Where(s => s.IsActive)
            .Sort(static b => b.OrderBy(s => s.Priority))
            .Select(static s => new AnalysisStyleDefinition(s.Id, s.Name, s.Icon, s.Description, s.Priority))
            .ToList(ct);

    public static string BuildPrompt(AnalysisStyle? style, PhotoContext ctx)
    {
        string raw;
        if (!string.IsNullOrEmpty(style?.FullPromptOverride))
        {
            raw = style.FullPromptOverride;
        }
        else
        {
            var (m, e, d) = (
                style?.MandatoryFields?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [],
                style?.EmphasisFields?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [],
                style?.DeemphasizedFields?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? []);
            var mLines = Catalog.Value.Fields
                .Where(f => f.Mandatory || m.Contains(f.Key))
                .Select(f => $"  - \"{f.Key}\": [{string.Join(", ", ResolveExamples(f, style))}]");
            var oLines = Catalog.Value.Fields
                .Where(f => !f.Mandatory && !m.Contains(f.Key) && !d.Contains(f.Key))
                .Select(f => $"  - \"{f.Key}\" (optional): [{string.Join(", ", e.Contains(f.Key) ? ResolveExamples(f, style) : f.Examples)}]");
            raw = $"Analyze the image clearly and concisely. Describe ONLY what is clearly visible—never guess.\n{style?.FocusInstructions?.Trim()}\nExpected fact keys & examples:\n{string.Join("\n", mLines)}\n{string.Join("\n", oLines)}";
        }

        var orient = ctx.AspectRatio > 1.3 ? "landscape" : ctx.AspectRatio < 0.8 ? "portrait" : "square";
        return raw
            .Replace("{{photoId}}", ctx.PhotoId)
            .Replace("{{width}}", ctx.Width.ToString())
            .Replace("{{height}}", ctx.Height.ToString())
            .Replace("{{aspectRatio}}", ctx.AspectRatio.ToString("F2"))
            .Replace("{{camera}}", ctx.CameraModel ?? "Unknown")
            .Replace("{{orientation}}", orient);
    }

    public static string GetClassificationPrompt(IEnumerable<AnalysisStyle> styles)
        => "Analyze this image and pick the single best matching style id:\n"
            + string.Join("\n", styles.OrderBy(s => s.Priority).Select(s => $"- {s.Id} ({s.Name.ToLowerInvariant()}): {s.Description}"));

    private static string[] ResolveExamples(FactField f, AnalysisStyle? s) => s switch
    {
        not null when f.Key == "composition" && s.EmphasisFields.Contains("composition details")
            => [.. f.Examples, "foreground-interest", "depth-layers", "golden-ratio"],
        not null when f.Key == "atmospherics" && s.EmphasisFields.Contains("atmospherics")
            => ["fog", "haze", "mist", "clouds", "rain", "snow", "god-rays", "dust", "morning-dew"],
        _ => f.Examples
    };
}

public record AiActivityEntry(string Action, string? PhotoId, DateTimeOffset TimestampUtc, AiReceipt Receipt);
public record AiActivitySnapshot(AiActivityEntry? LatestReceipt, IReadOnlyList<AiActivityEntry> History);

public static class AiActivityLog
{
    private static readonly object Gate = new();
    private static readonly List<AiActivityEntry> Entries = new();

    public static AiActivitySnapshot Snapshot()
    {
        lock (Gate)
        {
            var h = Entries.ToArray();
            return new(h.Length > 0 ? h[0] : null, h);
        }
    }

    public static void Record(string action, string? photoId, AiReceipt receipt)
    {
        lock (Gate)
        {
            Entries.Insert(0, new(action, photoId, DateTimeOffset.UtcNow, receipt));
            if (Entries.Count > 20) Entries.RemoveRange(20, Entries.Count - 20);
        }
    }
}

public static class PhotoWorkloads
{
    private static ILogger? Logger => (AppHost.Current?.GetService(typeof(ILoggerFactory)) as ILoggerFactory)?.CreateLogger("SnapVault.Workloads");

    public static async Task<List<PhotoAsset>> HybridSearch(string query, string? eventId = null, double alpha = 0.5, int topK = 20, CancellationToken ct = default)
    {
        var normalized = query?.Trim();
        if (string.IsNullOrEmpty(normalized)) return [];

        alpha = Math.Clamp(alpha, 0.0, 1.0);
        var limit = (int)Math.Min(Math.Max((long)topK * 2, 20), 200);
        var (scores, loaded) = (new Dictionary<string, double>(StringComparer.Ordinal), new Dictionary<string, PhotoAsset>(StringComparer.Ordinal));

        try
        {
            var traced = await Ai.Traced(() => PhotoAsset.Ai.SearchScored(normalized, s => s.Top(limit), ct));
            AiActivityLog.Record("HybridSearch", null, traced.Receipt);
            var vecHits = traced.Value.Where(m => string.IsNullOrEmpty(eventId) || m.Entity.EventId == eventId).ToList();
            for (var i = 0; i < vecHits.Count; i++)
            {
                loaded[vecHits[i].Entity.Id] = vecHits[i].Entity;
                scores[vecHits[i].Entity.Id] = alpha * ((1.0 / (60.0 + i)) * (0.5 + 0.5 * vecHits[i].Similarity));
            }
        }
        catch (Exception ex)
        {
            Logger?.LogDebug(ex, "Vector search skipped in HybridSearch");
        }

        if (alpha < 1.0)
        {
            try
            {
                var exactHits = string.IsNullOrEmpty(eventId)
                    ? await PhotoAsset.SearchScored(normalized, limit, ct)
                    : await PhotoAsset.Where(p => p.EventId == eventId).SearchScored(normalized, limit, ct);
                for (var i = 0; i < exactHits.Count; i++)
                {
                    var hit = exactHits[i];
                    loaded[hit.Entity.Id] = hit.Entity;
                    scores[hit.Entity.Id] = scores.GetValueOrDefault(hit.Entity.Id) + (1.0 - alpha) * (1.0 / (60.0 + i));
                }
            }
            catch (Exception ex)
            {
                Logger?.LogDebug(ex, "Keyword query leg skipped in HybridSearch");
            }
        }

        var rankedIds = scores.OrderByDescending(static kv => kv.Value).Take(topK).Select(static kv => kv.Key).ToList();
        var missing = rankedIds.Where(id => !loaded.ContainsKey(id)).ToList();
        if (missing.Count > 0)
        {
            foreach (var e in (await PhotoAsset.Get(missing, ct)).OfType<PhotoAsset>())
            {
                loaded[e.Id] = e;
            }
        }

        var photos = rankedIds.Where(loaded.ContainsKey).Select(id => loaded[id]).ToList();

        if (photos.Count > 1 && AppHost.Current?.GetService<IAiSourceRegistry>()?.GetAllSources().Any(static s => s.IsEnabled && s.Capabilities.ContainsKey(AiCapability.Rerank)) == true)
        {
            try
            {
                var rr = await Ai.Rerank(normalized, photos.Select(static p => $"{p.OriginalFileName} {p.MoodDescription} {p.SearchKeywords}".Trim()).ToArray(), ct);
                if (rr.Length > 0)
                {
                    photos = rr.OrderByDescending(static r => r.Score).Select(r => photos[r.Index]).ToList();
                }
            }
            catch (Exception ex)
            {
                Logger?.LogDebug(ex, "Optional AI rerank skipped");
            }
        }

        if (photos.Count > 0) return photos;

        try
        {
            var fallbackLimit = Math.Clamp(topK, 1, 200);
            var fallbackHits = string.IsNullOrEmpty(eventId)
                ? await PhotoAsset.SearchScored(normalized, fallbackLimit, ct)
                : await PhotoAsset.Where(p => p.EventId == eventId).SearchScored(normalized, fallbackLimit, ct);
            return fallbackHits.Select(static h => h.Entity).ToList();
        }
        catch (Exception ex)
        {
            Logger?.LogDebug(ex, "Fallback search skipped in HybridSearch");
            return [];
        }
    }

    public static async Task<PhotoAsset> ProcessUpload(
        string? eventId,
        Stream content,
        string fileName,
        string contentType,
        Func<double, string, Task>? reportProgress,
        CancellationToken ct = default)
    {
        async Task Progress(double f, string s)
        {
            if (reportProgress is not null)
            {
                try
                {
                    await reportProgress(f, s);
                }
                catch
                {
                }
            }
        }

        await Progress(0.05, PhotoProcessingStage.Upload);

        using var ms = new MemoryStream();
        await content.CopyToAsync(ms, ct);
        ms.Position = 0;

        var info = await MediaPipeline.From(ms, disposeSource: false).ProbeAsync(ct);
        ms.Position = 0;
        await Progress(0.25, PhotoProcessingStage.Exif);

        var (safeName, scratch) = (Path.GetFileName(fileName), new PhotoAsset());
        ExtractExif(scratch, ms);
        ms.Position = 0;

        if (string.IsNullOrEmpty(eventId))
        {
            var date = (scratch.CapturedAt ?? DateTime.UtcNow).Date;
            var dailyId = DeterministicId.From(Tenant.Current?.Id ?? "default", "daily", date.ToString("yyyy-MM-dd"));
            eventId = (await Event.Get(dailyId, ct) ?? await new Event
            {
                Id = dailyId,
                Name = date.ToString("MMMM d, yyyy"),
                Type = EventType.DailyAuto,
                EventDate = date,
                Description = $"Auto-generated album for {date:MMMM d, yyyy}",
                ProcessingStatus = ProcessingStatus.InProgress
            }.Save(ct)).Id;
        }

        var photo = await PhotoAsset.Upload(ms, StringId.New() + Path.GetExtension(safeName), contentType, ct: ct);
        (photo.EventId, photo.OriginalFileName, photo.UploadedAt, photo.Width, photo.Height) = (eventId, safeName, DateTime.UtcNow, info.Width, info.Height);
        (photo.CameraModel, photo.LensModel, photo.FocalLength, photo.Aperture, photo.ShutterSpeed, photo.ISO, photo.CapturedAt, photo.Location) =
            (scratch.CameraModel, scratch.LensModel, scratch.FocalLength, scratch.Aperture, scratch.ShutterSpeed, scratch.ISO, scratch.CapturedAt, scratch.Location);
        photo.ProcessingStatus = ProcessingStatus.InProgress;
        photo.SyncSearchKeywords();
        await photo.Save(ct);

        await Progress(0.5, PhotoProcessingStage.AiDescription);
        try
        {
            await GenerateCritique(photo, null, saveChanges: false, ct);
            photo.ProcessingStatus = ProcessingStatus.Completed;
            await photo.Save(ct);
            await Progress(1.0, PhotoProcessingStage.Completed);
        }
        catch (Exception ex)
        {
            Logger?.LogError(ex, "AI metadata failed for photo {PhotoId}", photo.Id);
        }

        await UpdateEventPhotoCount(photo.EventId, ct);
        return photo;
    }

    public static async Task GenerateCritique(PhotoAsset photo, string? styleId = null, bool saveChanges = true, CancellationToken ct = default)
    {
        try
        {
            var requested = !string.IsNullOrEmpty(styleId) ? await AnalysisStyle.Get(styleId, ct) : null;
            var style = requested is { IsActive: true }
                ? requested
                : !string.IsNullOrEmpty(photo.AiAnalysis?.AnalysisStyle) && await AnalysisStyle.Get(photo.AiAnalysis.AnalysisStyle, ct) is { IsActive: true } last
                    ? last
                    : null;
            var imageBytes = await RenderGalleryBytesAsync(photo, ct);
            var ctx = new PhotoContext(photo.Id, photo.Width, photo.Height, photo.Height == 0 ? 1.0 : (double)photo.Width / photo.Height, photo.CameraModel, photo.CapturedAt);

            var traced = await Ai.Traced(async () =>
            {
                var target = style is { IsSmartStyle: true } ? await ClassifyStyle(photo, imageBytes, ct) : style;
                var prompt = AnalysisCatalog.BuildPrompt(target, ctx);
                var critique = imageBytes.Length > 0
                    ? await Ai.Understand<PhotoCritique>(imageBytes, "image/jpeg", prompt, ct: ct)
                    : await ((IEntity)photo).Understand<PhotoCritique>(prompt, ct: ct);
                return MapCritique(photo, critique);
            });

            var analysis = traced.Value;
            if (traced.Receipt.TokensIn + traced.Receipt.TokensOut is > 0 and var tokens)
            {
                analysis.TokensUsed = tokens;
            }

            (analysis.AnalysisStyle, analysis.AnalyzedAt) = (style?.Id ?? "default", DateTime.UtcNow);
            photo.AiAnalysis = analysis;
            photo.SyncSearchKeywords();
            AiActivityLog.Record("Understand<PhotoCritique>", photo.Id, traced.Receipt);

            if (saveChanges)
            {
                await photo.Save(ct);
            }
        }
        catch (Exception ex)
        {
            Logger?.LogWarning(ex, "AI critique failed for photo {PhotoId}, continuing without it", photo.Id);
        }
    }

    public static async Task<PhotoAsset> RegenerateCritique(string photoId, string? styleId = null, CancellationToken ct = default)
    {
        var photo = await PhotoAsset.Get(photoId, ct) ?? throw new InvalidOperationException($"Photo {photoId} not found");
        var summaryLocked = photo.AiAnalysis?.SummaryLocked == true;
        var lockedSummary = summaryLocked ? photo.AiAnalysis!.Summary : null;
        var lockedFacts = (photo.AiAnalysis?.LockedFactKeys ?? [])
            .Where(k => photo.AiAnalysis!.Facts.ContainsKey(k))
            .ToDictionary(k => k, k => photo.AiAnalysis!.Facts[k]);

        await GenerateCritique(photo, styleId, saveChanges: false, ct);
        if (photo.AiAnalysis is not null)
        {
            if (summaryLocked && lockedSummary is not null)
            {
                photo.AiAnalysis.Summary = lockedSummary;
                photo.AiAnalysis.SummaryLocked = true;
            }

            if (lockedFacts.Count > 0)
            {
                foreach (var (k, v) in lockedFacts)
                {
                    photo.AiAnalysis.Facts[k] = v;
                }

                photo.AiAnalysis.LockedFactKeys = new(lockedFacts.Keys);
            }
        }

        photo.SyncSearchKeywords();
        return await photo.Save(ct);
    }

    public static async Task<PhotoAsset?> Restyle(string photoId, CancellationToken ct = default)
    {
        if (await PhotoAsset.Get(photoId, ct) is not { } photo) return null;

        var traced = await Ai.Traced(async () =>
        {
            if (string.IsNullOrEmpty(photo.Key)) return await PhotoRestyle.Render(photo, ct);

            byte[] bytes;
            try
            {
                bytes = await RenderGalleryBytesAsync(photo, ct);
            }
            catch
            {
                bytes = await photo.ReadAllBytes(ct);
            }

            return await PhotoRestyle.Edit(bytes, photo, ct);
        });

        var artifact = traced.Value;
        AiActivityLog.Record("PhotoRestyle", photo.Id, traced.Receipt);

        var (w, h) = (photo.Width, photo.Height);
        try
        {
            using var s = new MemoryStream(artifact.Data);
            var p = await MediaPipeline.From(s, disposeSource: false).ProbeAsync(ct);
            (w, h) = (p.Width, p.Height);
        }
        catch
        {
        }

        var ext = Path.GetExtension(artifact.FileName);
        if (string.IsNullOrWhiteSpace(ext)) ext = ".png";

        var (key, baseName, tokens) = (StringId.New() + ext, Path.GetFileNameWithoutExtension(photo.OriginalFileName), traced.Receipt.TokensIn + traced.Receipt.TokensOut);
        List<string> tags = photo.AutoTags.Count > 0 ? [.. photo.AutoTags, "restyled"] : ["restyled"];
        var restyled = new PhotoAsset
        {
            Key = key,
            Name = key,
            EventId = photo.EventId,
            UploadedAt = DateTime.UtcNow,
            CapturedAt = photo.CapturedAt,
            OriginalFileName = $"{(string.IsNullOrWhiteSpace(baseName) ? photo.Id : baseName)}-restyle{ext}",
            Width = w,
            Height = h,
            ProcessingStatus = ProcessingStatus.Completed,
            MoodDescription = photo.MoodDescription,
            AutoTags = tags,
            AiAnalysis = new AiAnalysis
            {
                Summary = artifact.RevisedPrompt ?? $"Artistic editorial restyle of {photo.OriginalFileName}",
                Tags = tags,
                AnalysisStyle = "restyle",
                AnalyzedAt = DateTime.UtcNow,
                TokensUsed = tokens > 0 ? tokens : null
            }
        };

        restyled.SyncSearchKeywords();
        restyled.AttachSource(photo.Id, "restyle");
        await artifact.SaveTo(restyled, ct);
        await UpdateEventPhotoCount(photo.EventId, ct);
        return restyled;
    }

    private static async Task<byte[]> RenderGalleryBytesAsync(PhotoAsset photo, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(photo.Key)) return [];
        await using var orig = await photo.OpenRead(ct);
        using var buf = new MemoryStream();
        await orig.AsMedia().Apply(PhotoRecipes.Gallery()).WriteToAsync(buf, ct);
        return buf.ToArray();
    }

    private static async Task<AnalysisStyle> ClassifyStyle(PhotoAsset photo, byte[] imageBytes, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(photo.InferredStyleId) && await AnalysisStyle.Get(photo.InferredStyleId, ct) is { IsActive: true, IsSmartStyle: false } cached)
        {
            return cached;
        }

        var styles = await AnalysisStyle.Where(s => !s.IsSmartStyle && s.IsActive && s.IsSystemStyle).ToList(ct);
        if (!styles.Any())
        {
            return await AnalysisStyle.Where(s => s.IsActive).First(ct)
                ?? throw new InvalidOperationException("No active analysis styles found");
        }

        var prompt = AnalysisCatalog.GetClassificationPrompt(styles);
        var id = (imageBytes.Length > 0
            ? await Ai.Understand<StylePick>(imageBytes, "image/jpeg", prompt, ct: ct)
            : await ((IEntity)photo).Understand<StylePick>(prompt, ct: ct)).StyleId?.Trim() ?? "";
        var detected = styles.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase) || s.Name.Contains(id, StringComparison.OrdinalIgnoreCase))
            ?? styles.OrderBy(static s => s.Priority).First();

        (photo.InferredStyleId, photo.InferredAt) = (detected.Id, DateTime.UtcNow);
        await photo.Save(ct);
        return detected;
    }

    private static AiAnalysis MapCritique(PhotoAsset photo, PhotoCritique c)
    {
        var tags = c.Tags.Select(static t => t.Trim()).Where(static t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var facts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in c.Facts.Where(static f => !string.IsNullOrWhiteSpace(f.Key)))
        {
            facts[f.Key.Trim().ToLowerInvariant()] = string.Join(", ", f.Values.Select(static v => v.Trim()).Where(static v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(c.Mood) && !facts.ContainsKey("mood"))
        {
            facts["mood"] = c.Mood.Trim().ToLowerInvariant();
        }

        if (c.DominantColors.Count > 0 && !facts.ContainsKey("palette"))
        {
            facts["palette"] = string.Join(", ", c.DominantColors.Select(static x => x.Trim().ToLowerInvariant()).Where(static x => x.Length > 0));
        }

        (photo.MoodDescription, photo.AutoTags) = (c.Mood.Trim(), tags);
        photo.DetectedObjects = c.DetectedObjects.Select(static o => o.Trim()).Where(static o => !string.IsNullOrWhiteSpace(o)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new AiAnalysis { Tags = tags, Summary = c.Description.Trim(), Facts = facts };
    }

    private static void ExtractExif(PhotoAsset photo, Stream stream)
    {
        try
        {
            stream.Position = 0;
            var dirs = ImageMetadataReader.ReadMetadata(stream);
            photo.CameraModel = dirs.OfType<ExifIfd0Directory>().FirstOrDefault()?.GetString(ExifDirectoryBase.TagModel);
            if (dirs.OfType<ExifSubIfdDirectory>().FirstOrDefault() is { } exif)
            {
                photo.LensModel = exif.GetString(ExifDirectoryBase.TagLensModel);
                if (exif.TryGetRational(ExifDirectoryBase.TagFocalLength, out var fl)) photo.FocalLength = $"{fl.ToSimpleString()}mm";
                if (exif.TryGetRational(ExifDirectoryBase.TagFNumber, out var ap)) photo.Aperture = $"f/{ap.ToSimpleString()}";
                if (exif.TryGetRational(ExifDirectoryBase.TagExposureTime, out var sh)) photo.ShutterSpeed = sh.ToSimpleString(allowDecimal: false);
                if (exif.TryGetInt32(ExifDirectoryBase.TagIsoEquivalent, out var iso)) photo.ISO = iso;
                if (exif.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var cap)) photo.CapturedAt = DateTime.SpecifyKind(cap, DateTimeKind.Utc);
            }

            if (dirs.OfType<GpsDirectory>().FirstOrDefault() is { } gps && gps.GetGeoLocation() is { } loc)
            {
                photo.Location = new GpsCoordinates
                {
                    Latitude = loc.Latitude,
                    Longitude = loc.Longitude,
                    Altitude = gps.TryGetRational(GpsDirectory.TagAltitude, out var alt)
                        ? (gps.TryGetInt32(GpsDirectory.TagAltitudeRef, out var r) && r == 1 ? -alt.ToDouble() : alt.ToDouble())
                        : null
                };
            }
        }
        catch (Exception ex)
        {
            Logger?.LogWarning(ex, "Failed to extract EXIF metadata");
        }
    }

    private static async Task UpdateEventPhotoCount(string eventId, CancellationToken ct)
    {
        try
        {
            if (await Event.Get(eventId, ct) is { } evt)
            {
                evt.PhotoCount = (int)await PhotoAsset.Where(p => p.EventId == eventId).Count.Optimized(ct);
                evt.ProcessingStatus = ProcessingStatus.Completed;
                await evt.Save(ct);
            }
        }
        catch
        {
        }
    }
}

public static class PhotoProcessingStage
{
    public const string Queued = "queued";
    public const string Upload = "upload";
    public const string Exif = "exif";
    public const string Thumbnails = "thumbnails";
    public const string AiDescription = "ai-description";
    public const string Embedding = "embedding";
    public const string Completed = "completed";
}

public record PhotoProgressEvent
{
    public string JobId { get; init; } = "";
    public string WorkItemId { get; init; } = "";
    public string PhotoId { get; init; } = "";
    public string FileName { get; init; } = "";
    public string Status { get; init; } = "";
    public string Stage { get; init; } = "";
    public string? Error { get; init; }
}

public record JobCompletionEvent
{
    public string JobId { get; init; } = "";
    public string Status { get; init; } = "";
    public int TotalPhotos { get; init; }
    public int SuccessCount { get; init; }
    public int FailureCount { get; init; }
    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
}

[JobAction(Ingest, Timeout = "00:15:00", MaxAttempts = 3), JobAction(Reanalyze, Timeout = "00:10:00", MaxAttempts = 3)]
public class PhotoProcessingJob : Entity, IKoanJob<PhotoProcessingJob>
{
    public const string Ingest = nameof(Ingest);
    public const string Reanalyze = nameof(Reanalyze);

    public record Snapshot(IReadOnlyList<PhotoProgressEvent> Photos, bool IsComplete, JobCompletionEvent? Completion);

    public string? EventId { get; set; }
    public string OriginalFileName { get; set; } = "";
    public string ContentType { get; set; } = "application/octet-stream";
    public string StagingKey { get; set; } = "";
    public string BatchJobId { get; set; } = "";
    public string? PhotoId { get; set; }
    public string? AnalysisStyleId { get; set; }

    public static async Task Execute(PhotoProcessingJob job, JobContext ctx, CancellationToken ct)
    {
        if (ctx.Action == Ingest)
        {
            await using (var raw = await UploadStaging.OpenRead(job.StagingKey, ct))
            {
                job.PhotoId = (await PhotoWorkloads.ProcessUpload(job.EventId, raw, job.OriginalFileName, job.ContentType, (f, s) => ctx.Progress(f, s), ct)).Id;
            }

            try
            {
                await UploadStaging.Ref(job.StagingKey).Delete(ct);
            }
            catch
            {
            }
        }
        else if (ctx.Action == Reanalyze && !string.IsNullOrEmpty(job.PhotoId))
        {
            await ctx.Step("reanalyze", token => PhotoWorkloads.RegenerateCritique(job.PhotoId, job.AnalysisStyleId, token), ct);
        }
    }

    public static async Task<Snapshot> GetBatchProgressAsync(string batchId, CancellationToken ct = default)
    {
        var items = await PhotoProcessingJob.Where(j => j.BatchJobId == batchId).ToList(ct);
        if (items.Count == 0)
        {
            return new([], IsComplete: true, new JobCompletionEvent { JobId = batchId, Status = "completed" });
        }

        var (photos, records) = (new List<PhotoProgressEvent>(items.Count), new List<JobRecord?>(items.Count));
        foreach (var item in items)
        {
            var rec = (await PhotoProcessingJob.Jobs.Query(new JobQuery(WorkId: item.Id), ct)).OrderByDescending(r => r.FirstSubmittedAt).FirstOrDefault();
            records.Add(rec);
            var status = rec?.Status switch
            {
                null or JobStatus.Created or JobStatus.Queued => "queued",
                JobStatus.Running => "processing",
                JobStatus.Completed => "completed",
                JobStatus.Cancelled => "cancelled",
                _ => "failed"
            };

            photos.Add(new()
            {
                JobId = batchId,
                WorkItemId = item.Id,
                PhotoId = item.PhotoId ?? "",
                FileName = item.OriginalFileName,
                Status = status,
                Stage = !string.IsNullOrEmpty(rec?.ProgressMessage) ? rec!.ProgressMessage! : status,
                Error = SafeError(rec)
            });
        }

        if (!records.All(r => r is { IsTerminal: true }))
        {
            return new(photos, IsComplete: false, Completion: null);
        }

        var (success, failure) = (records.Count(r => r!.Status == JobStatus.Completed), records.Count(r => r!.Status != JobStatus.Completed));
        return new(
            photos,
            IsComplete: true,
            new()
            {
                JobId = batchId,
                Status = failure == 0 ? "completed" : success == 0 ? "failed" : "partial-success",
                TotalPhotos = records.Count,
                SuccessCount = success,
                FailureCount = failure,
                Errors = records.Select(SafeError).Where(e => e is not null).Cast<string>().ToArray()
            });
    }

    public static async IAsyncEnumerable<SseEnvelope> StreamBatchProgressAsync(string batchId, [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMinutes(30));
        var last = new Dictionary<string, string>(StringComparer.Ordinal);

        while (true)
        {
            Snapshot snap;
            try
            {
                snap = await GetBatchProgressAsync(batchId, cts.Token);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }

            foreach (var ev in snap.Photos)
            {
                var json = JsonSerializer.Serialize(ev, KoanJson.WireOptions);
                if (last.TryGetValue(ev.WorkItemId, out var prev) && prev == json) continue;
                last[ev.WorkItemId] = json;
                yield return new SseEnvelope("PhotoProgress", json);
            }

            if (snap.IsComplete)
            {
                yield return new SseEnvelope("JobCompleted", JsonSerializer.Serialize(snap.Completion, KoanJson.WireOptions));
                yield break;
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cts.Token);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }
        }
    }

    private static string? SafeError(JobRecord? rec)
        => rec is { IsTerminal: true } && rec.Status is not JobStatus.Completed and not JobStatus.Cancelled
            ? "Processing failed. Please retry; if it persists, check the server logs."
            : null;
}
