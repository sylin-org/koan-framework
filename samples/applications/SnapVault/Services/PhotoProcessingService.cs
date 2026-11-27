using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Koan.AI;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Sources;
using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Vector;
using Koan.Media;
using Koan.Media.Core.Extensions;
using Koan.Media.Core.Pipeline;
using Koan.Tenancy;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using Microsoft.Extensions.Logging;
using SnapVault.Media;
using SnapVault.Models;
using SnapVault.Progress;
using SnapVault.Services.AI;

namespace SnapVault.Services;

/// <summary>
/// Processes studio uploads through storage, EXIF extraction, daily-event organization, optional AI vision,
/// restyling, and attribute-driven embedding.
/// </summary>
public sealed class PhotoProcessingService
{
    private readonly ILogger<PhotoProcessingService> _logger;
    private readonly AnalysisCatalog _catalog;
    private readonly IAiSourceRegistry? _sourceRegistry;

    public PhotoProcessingService(
        ILogger<PhotoProcessingService> logger,
        AnalysisCatalog catalog,
        IAiSourceRegistry? sourceRegistry = null)
    {
        _logger = logger;
        _catalog = catalog;
        _sourceRegistry = sourceRegistry;
    }

    public async Task<PhotoAsset> ProcessUpload(
        string? eventId, Stream content, string fileName, string contentType,
        Func<double, string, Task>? reportProgress, CancellationToken ct = default)
    {
        _logger.LogInformation("Processing upload: {FileName} for event {EventId}", fileName, eventId ?? "auto");

        async Task Progress(double fraction, string stage)
        {
            if (reportProgress is null) return;
            try { await reportProgress(fraction, stage); }
            catch (Exception ex) { _logger.LogWarning(ex, "Failed to report progress ({Stage})", stage); }
        }

        await Progress(0.05, PhotoProcessingStage.Upload);

        using var sourceStream = new MemoryStream();
        await content.CopyToAsync(sourceStream, ct);
        sourceStream.Position = 0;

        var info = await MediaPipeline.From(sourceStream, disposeSource: false).ProbeAsync(ct);
        var (width, height) = (info.Width, info.Height);
        sourceStream.Position = 0;

        await Progress(0.25, PhotoProcessingStage.Exif);

        var scratch = new PhotoAsset { Width = width, Height = height };
        ExtractExifMetadata(scratch, sourceStream);
        sourceStream.Position = 0;

        var resolvedEventId = eventId;
        if (string.IsNullOrEmpty(resolvedEventId))
        {
            var eventDate = scratch.CapturedAt ?? DateTime.UtcNow;
            var dailyEvent = await GetOrCreateDailyEvent(eventDate, ct);
            resolvedEventId = dailyEvent.Id;
        }

        // Unique blob key per upload prevents same-named uploads from overwriting each other.
        var safeFileName = Path.GetFileName(fileName);
        var storageName = StringId.New() + Path.GetExtension(safeFileName);
        var photo = await PhotoAsset.Upload(sourceStream, storageName, contentType, ct: ct);
        photo.EventId = resolvedEventId!;
        photo.OriginalFileName = safeFileName;
        photo.UploadedAt = DateTime.UtcNow;
        photo.Width = width;
        photo.Height = height;
        photo.CameraModel = scratch.CameraModel;
        photo.LensModel = scratch.LensModel;
        photo.FocalLength = scratch.FocalLength;
        photo.Aperture = scratch.Aperture;
        photo.ShutterSpeed = scratch.ShutterSpeed;
        photo.ISO = scratch.ISO;
        photo.CapturedAt = scratch.CapturedAt;
        photo.Location = scratch.Location;
        photo.ProcessingStatus = ProcessingStatus.InProgress;
        await photo.Save(ct);

        await Progress(0.5, PhotoProcessingStage.AiDescription);

        try
        {
            await GenerateAIMetadata(photo, ct);
            await Progress(1.0, PhotoProcessingStage.Completed);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "AI metadata generation failed for photo {PhotoId}; stored without analysis", photo.Id);
        }

        await UpdateEventPhotoCount(photo.EventId, ct);
        return photo;
    }

    public async Task<PhotoAsset> GenerateAIMetadata(PhotoAsset photo, CancellationToken ct = default)
    {
        try
        {
            await GenerateDetailedDescription(photo, null, ct, saveChanges: false);
            photo.ProcessingStatus = ProcessingStatus.Completed;
            await photo.Save(ct);
            return photo;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to generate AI metadata for photo {PhotoId}", photo.Id);
            try
            {
                photo.ProcessingStatus = ProcessingStatus.Failed;
                await photo.Save(ct);
            }
            catch (Exception saveEx)
            {
                _logger.LogWarning(saveEx, "Failed to persist Failed status for photo {PhotoId}", photo.Id);
            }
            throw;
        }
    }

    public async Task<List<PhotoAsset>> SemanticSearch(string query, string? eventId = null, double alpha = 0.5, int topK = 20, CancellationToken ct = default)
    {
        try
        {
            if (!Vector<PhotoAsset>.IsAvailable)
                return await FallbackKeywordSearch(query, eventId, topK, ct);

            var queryVector = await Ai.Embed(query, new EmbedOptions { Model = "nomic-embed-text" }, ct);
            var vectorResults = await Vector<PhotoAsset>.Search(
                queryVector,
                vectorQuery =>
                {
                    vectorQuery.Top(topK).Text(query).SemanticWeight(alpha);
                    if (!string.IsNullOrEmpty(eventId))
                        vectorQuery.Where(Filter.Eq("EventId", eventId));
                },
                ct);

            var ids = vectorResults.Items
                .Select(static m => m.Id)
                .Where(static id => !string.IsNullOrEmpty(id))
                .ToList();
            if (ids.Count == 0) return [];

            var loaded = await PhotoAsset.Get(ids, ct);
            var byId = loaded.OfType<PhotoAsset>().ToDictionary(static p => p.Id, StringComparer.Ordinal);
            var photos = ids.Where(byId.ContainsKey).Select(id => byId[id]).ToList();

            if (photos.Count > 1 && HasEnabledReranker())
            {
                try
                {
                    var docs = photos.Select(static p =>
                        $"{p.OriginalFileName} {p.MoodDescription} {string.Join(' ', p.AutoTags)} {p.AiAnalysis?.ToEmbeddingText()}".Trim())
                        .ToArray();
                    var ranked = await Ai.Rerank(query, docs, ct);
                    if (ranked.Length > 0)
                        photos = ranked.OrderByDescending(static r => r.Score).Select(r => photos[r.Index]).ToList();
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Optional AI reranking skipped; keeping vector order");
                }
            }

            return photos;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Semantic search failed, using fallback");
            return await FallbackKeywordSearch(query, eventId, topK, ct);
        }
    }

    private bool HasEnabledReranker() =>
        _sourceRegistry?.GetAllSources().Any(static s =>
            s.IsEnabled && s.Capabilities.ContainsKey(AiCapability.Rerank)) == true;

    private async Task<List<PhotoAsset>> FallbackKeywordSearch(string query, string? eventId, int topK, CancellationToken ct)
    {
        var normalizedQuery = query?.Trim();
        if (string.IsNullOrEmpty(normalizedQuery)) return [];

        var queryLower = normalizedQuery.ToLower();
        var photos = await PhotoAsset.Query(p =>
            (string.IsNullOrEmpty(eventId) || p.EventId == eventId) &&
            ((p.OriginalFileName != null && p.OriginalFileName.ToLower().Contains(queryLower)) ||
             (p.AutoTags != null && p.AutoTags.Any(t => t != null && t.ToLower().Contains(queryLower))) ||
             (p.MoodDescription != null && p.MoodDescription.ToLower().Contains(queryLower))), ct);

        return photos.Take(topK).ToList();
    }

    private void ExtractExifMetadata(PhotoAsset photo, Stream stream)
    {
        try
        {
            stream.Position = 0;
            var directories = ImageMetadataReader.ReadMetadata(stream);
            var camera = directories.OfType<ExifIfd0Directory>().FirstOrDefault();
            var exif = directories.OfType<ExifSubIfdDirectory>().FirstOrDefault();
            var gps = directories.OfType<GpsDirectory>().FirstOrDefault();

            photo.CameraModel = camera?.GetString(ExifDirectoryBase.TagModel);
            if (exif is not null)
            {
                photo.LensModel = exif.GetString(ExifDirectoryBase.TagLensModel);
                if (exif.TryGetRational(ExifDirectoryBase.TagFocalLength, out var focalLength))
                    photo.FocalLength = $"{focalLength.ToSimpleString()}mm";
                if (exif.TryGetRational(ExifDirectoryBase.TagFNumber, out var aperture))
                    photo.Aperture = $"f/{aperture.ToSimpleString()}";
                if (exif.TryGetRational(ExifDirectoryBase.TagExposureTime, out var shutter))
                    photo.ShutterSpeed = shutter.ToSimpleString(allowDecimal: false);
                if (exif.TryGetInt32(ExifDirectoryBase.TagIsoEquivalent, out var iso))
                    photo.ISO = iso;
                if (exif.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var capturedAt))
                    photo.CapturedAt = DateTime.SpecifyKind(capturedAt, DateTimeKind.Utc);
            }

            if (gps?.GetGeoLocation() is { } location)
            {
                photo.Location = new GpsCoordinates { Latitude = location.Latitude, Longitude = location.Longitude };
                if (gps.TryGetRational(GpsDirectory.TagAltitude, out var altitudeValue))
                {
                    var altitude = altitudeValue.ToDouble();
                    if (gps.TryGetInt32(GpsDirectory.TagAltitudeRef, out var altitudeRef) && altitudeRef == 1)
                        altitude = -altitude;
                    photo.Location.Altitude = altitude;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to extract EXIF metadata");
        }
    }

    private async Task GenerateDetailedDescription(
        PhotoAsset photo,
        string? analysisStyleId = null,
        CancellationToken ct = default,
        bool saveChanges = true)
    {
        try
        {
            var stopwatch = Stopwatch.StartNew();
            var styleEntity = await ResolveAnalysisStyle(analysisStyleId, photo, ct);
            var effectiveStyleName = styleEntity?.Name ?? "default";

            var imageBytes = await RenderGalleryBytesAsync(photo, ct);

            var context = new PhotoContext(
                PhotoId: photo.Id,
                Width: photo.Width,
                Height: photo.Height,
                AspectRatio: photo.Height == 0 ? 1.0 : (double)photo.Width / photo.Height,
                CameraModel: photo.CameraModel,
                CapturedAt: photo.CapturedAt,
                ExifData: null);

            string prompt;
            if (styleEntity is null)
            {
                prompt = _catalog.RenderPrompt();
            }
            else if (styleEntity.IsSmartStyle)
            {
                var detectedStyle = await ClassifyImageStyle(photo, imageBytes, ct);
                prompt = _catalog.RenderPrompt(detectedStyle);
                effectiveStyleName = $"smart->{detectedStyle.Name}";
            }
            else
            {
                prompt = _catalog.RenderPrompt(styleEntity);
            }

            prompt = _catalog.SubstituteVariables(prompt, context);

            AiAnalysis analysis;
            if (!string.IsNullOrEmpty(styleEntity?.FullPromptOverride))
            {
                var raw = await Ai.Chat(prompt, new ChatOptions { Image = imageBytes, ImageMimeType = "image/jpeg" }, ct);
                analysis = ParseLegacyOverrideResponse(raw) ?? AiAnalysis.CreateError("Failed to parse AI vision response");
            }
            else
            {
                var critique = imageBytes.Length > 0
                    ? await Ai.Understand<PhotoCritique>(imageBytes, "image/jpeg", prompt, ct: ct)
                    : await ((IEntity)photo).Understand<PhotoCritique>(prompt, ct: ct);

                analysis = MapCritique(photo, critique);
            }

            analysis.AnalysisStyle = styleEntity?.Id ?? "default";
            analysis.AnalyzedAt = DateTime.UtcNow;

            photo.AiAnalysis = analysis;
            if (saveChanges)
                await photo.Save(ct);

            stopwatch.Stop();
            _logger.LogInformation("AI analysis generated for photo {PhotoId} in {ElapsedMs}ms: style={Style}, tags={TagCount}, facts={FactCount}",
                photo.Id, stopwatch.ElapsedMilliseconds, effectiveStyleName, analysis.Tags.Count, analysis.Facts.Count);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to generate AI analysis for photo {PhotoId}, continuing without it", photo.Id);
        }
    }

    private static async Task<byte[]> RenderGalleryBytesAsync(PhotoAsset photo, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(photo.Key))
            return [];

        await using var original = await photo.OpenRead(ct);
        using var galleryBuffer = new MemoryStream();
        await original.AsMedia().Apply(PhotoRecipes.Gallery()).WriteToAsync(galleryBuffer, ct);
        return galleryBuffer.ToArray();
    }

    private static AiAnalysis MapCritique(PhotoAsset photo, PhotoCritique critique)
    {
        var tags = critique.Tags
            .Select(static t => t.Trim())
            .Where(static t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var facts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var fact in critique.Facts)
        {
            if (string.IsNullOrWhiteSpace(fact.Key)) continue;
            var key = fact.Key.Trim().ToLowerInvariant();
            var values = fact.Values
                .Select(static v => v.Trim())
                .Where(static v => !string.IsNullOrWhiteSpace(v))
                .Distinct(StringComparer.OrdinalIgnoreCase);
            facts[key] = string.Join(", ", values);
        }

        if (!string.IsNullOrWhiteSpace(critique.Mood) && !facts.ContainsKey("mood"))
            facts["mood"] = critique.Mood.Trim().ToLowerInvariant();
        if (critique.DominantColors.Count > 0 && !facts.ContainsKey("palette"))
            facts["palette"] = string.Join(", ", critique.DominantColors.Select(static c => c.Trim().ToLowerInvariant()).Where(static c => c.Length > 0));

        photo.MoodDescription = critique.Mood.Trim();
        photo.DetectedObjects = critique.DetectedObjects
            .Select(static o => o.Trim())
            .Where(static o => !string.IsNullOrWhiteSpace(o))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        photo.AutoTags = tags;

        return new AiAnalysis
        {
            Tags = tags,
            Summary = critique.Description.Trim(),
            Facts = facts,
        };
    }

    private static AiAnalysis? ParseLegacyOverrideResponse(string response)
    {
        if (string.IsNullOrWhiteSpace(response)) return null;
        var cleaned = Regex.Replace(response, @"```(?:json)?\s*|\s*```", "", RegexOptions.IgnoreCase | RegexOptions.Multiline).Trim();
        try
        {
            using var doc = JsonDocument.Parse(cleaned);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;

            var analysis = new AiAnalysis();
            if (doc.RootElement.TryGetProperty("tags", out var tagsEl) && tagsEl.ValueKind == JsonValueKind.Array)
            {
                analysis.Tags = tagsEl.EnumerateArray()
                    .Select(static e => e.GetString()?.Trim())
                    .Where(static t => !string.IsNullOrWhiteSpace(t))
                    .Cast<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            if (doc.RootElement.TryGetProperty("summary", out var summaryEl) && summaryEl.ValueKind == JsonValueKind.String)
                analysis.Summary = summaryEl.GetString() ?? "";
            if (doc.RootElement.TryGetProperty("facts", out var factsEl) && factsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in factsEl.EnumerateObject())
                {
                    var key = prop.Name.ToLowerInvariant();
                    analysis.Facts[key] = prop.Value.ValueKind == JsonValueKind.Array
                        ? string.Join(", ", prop.Value.EnumerateArray().Select(static v => v.ToString().Trim()).Where(static v => v.Length > 0))
                        : prop.Value.ToString();
                }
            }
            return analysis;
        }
        catch
        {
            return null;
        }
    }

    private async Task<AnalysisStyle?> ResolveAnalysisStyle(string? requestedId, PhotoAsset photo, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(requestedId))
        {
            var requested = await AnalysisStyle.Get(requestedId, ct);
            if (requested is { IsActive: true }) return requested;
            _logger.LogWarning("Invalid or inactive analysis style '{StyleId}' requested, falling back to default", requestedId);
        }

        if (!string.IsNullOrEmpty(photo.AiAnalysis?.AnalysisStyle))
        {
            var lastUsed = await AnalysisStyle.Get(photo.AiAnalysis.AnalysisStyle, ct);
            if (lastUsed is { IsActive: true }) return lastUsed;
        }

        return null;
    }

    private async Task<AnalysisStyle> ClassifyImageStyle(PhotoAsset photo, byte[] imageBytes, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(photo.InferredStyleId))
        {
            var cached = await AnalysisStyle.Get(photo.InferredStyleId, ct);
            if (cached is { IsActive: true, IsSmartStyle: false })
                return cached;
        }

        var availableStyles = await AnalysisStyle.Query(s => !s.IsSmartStyle && s.IsActive && s.IsSystemStyle, ct);
        if (!availableStyles.Any())
        {
            var fallback = await AnalysisStyle.Query(s => s.IsActive, ct);
            return fallback.FirstOrDefault() ?? throw new InvalidOperationException("No active analysis styles found");
        }

        var classificationPrompt = _catalog.GetClassificationPrompt(availableStyles);
        var classificationResponse = await Ai.Chat(classificationPrompt, new ChatOptions
        {
            Image = imageBytes,
            ImageMimeType = "image/jpeg"
        }, ct);

        var detectedStyleName = classificationResponse.Trim().ToLowerInvariant();
        var detectedStyle = availableStyles.FirstOrDefault(s =>
            s.Name.Contains(detectedStyleName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(s.Id, detectedStyleName, StringComparison.OrdinalIgnoreCase))
            ?? availableStyles.OrderBy(static s => s.Priority).First();

        photo.InferredStyleId = detectedStyle.Id;
        photo.InferredAt = DateTime.UtcNow;
        await photo.Save(ct);
        return detectedStyle;
    }

    private async Task<Event> GetOrCreateDailyEvent(DateTime date, CancellationToken ct)
    {
        var normalizedDate = date.Date;
        var eventName = normalizedDate.ToString("MMMM d, yyyy");
        var tenant = Tenant.Current?.Id ?? "default";
        var deterministicId = DeterministicId.From(tenant, "daily", normalizedDate.ToString("yyyy-MM-dd"));

        var existing = await Event.Get(deterministicId, ct);
        if (existing is not null) return existing;

        var newEvent = new Event
        {
            Id = deterministicId,
            Name = eventName,
            Type = EventType.DailyAuto,
            EventDate = normalizedDate,
            Description = $"Auto-generated album for photos taken on {eventName}",
            CreatedAt = DateTime.UtcNow,
            ProcessingStatus = ProcessingStatus.InProgress
        };
        await newEvent.Save(ct);
        return newEvent;
    }

    private async Task UpdateEventPhotoCount(string eventId, CancellationToken ct)
    {
        try
        {
            var evt = await Event.Get(eventId, ct);
            if (evt is null) return;

            evt.PhotoCount = (int)await PhotoAsset.Count.Where(p => p.EventId == eventId, ct: ct);
            evt.ProcessingStatus = ProcessingStatus.Completed;
            await evt.Save(ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to update event photo count for {EventId}", eventId);
        }
    }

    /// <summary>Regenerate AI analysis while preserving locked facts and summary.</summary>
    public async Task<PhotoAsset> RegenerateAIAnalysis(string photoId, string? analysisStyle = null, CancellationToken ct = default)
    {
        var photo = await PhotoAsset.Get(photoId, ct)
            ?? throw new InvalidOperationException($"Photo {photoId} not found");

        var summaryWasLocked = photo.AiAnalysis?.SummaryLocked == true;
        var lockedSummary = summaryWasLocked ? photo.AiAnalysis!.Summary : null;
        var lockedFacts = new Dictionary<string, string>();

        if (photo.AiAnalysis?.LockedFactKeys is { Count: > 0 })
        {
            foreach (var factKey in photo.AiAnalysis.LockedFactKeys)
            {
                if (photo.AiAnalysis.Facts.TryGetValue(factKey, out var value))
                    lockedFacts[factKey] = value;
            }
        }

        await GenerateDetailedDescription(photo, analysisStyle, ct, saveChanges: false);

        if (photo.AiAnalysis is not null)
        {
            if (summaryWasLocked && lockedSummary is not null)
            {
                photo.AiAnalysis.Summary = lockedSummary;
                photo.AiAnalysis.SummaryLocked = true;
            }
            if (lockedFacts.Count > 0)
            {
                foreach (var (factKey, value) in lockedFacts)
                    photo.AiAnalysis.Facts[factKey] = value;
                photo.AiAnalysis.LockedFactKeys = new HashSet<string>(lockedFacts.Keys);
            }
        }

        await photo.Save(ct);
        return photo;
    }

    /// <summary>Create an artistic editorial restyle of an existing photo using the PhotoRestyle AiImage workload.</summary>
    public async Task<PhotoAsset?> RestylePhoto(string photoId, CancellationToken ct = default)
    {
        var photo = await PhotoAsset.Get(photoId, ct);
        if (photo is null) return null;

        AiMediaArtifact artifact;
        if (!string.IsNullOrEmpty(photo.Key))
        {
            byte[] sourceBytes;
            try { sourceBytes = await RenderGalleryBytesAsync(photo, ct); }
            catch { sourceBytes = await photo.ReadAllBytes(ct); }
            artifact = await PhotoRestyle.Edit(sourceBytes, photo, ct);
        }
        else
        {
            artifact = await PhotoRestyle.Render(photo, ct);
        }

        int width = photo.Width;
        int height = photo.Height;
        try
        {
            using var probeStream = new MemoryStream(artifact.Data);
            var probed = await MediaPipeline.From(probeStream, disposeSource: false).ProbeAsync(ct);
            width = probed.Width;
            height = probed.Height;
        }
        catch { /* keep fallback dimensions */ }

        var ext = Path.GetExtension(artifact.FileName);
        if (string.IsNullOrWhiteSpace(ext)) ext = ".png";
        var storageKey = StringId.New() + ext;
        var baseName = Path.GetFileNameWithoutExtension(photo.OriginalFileName);

        var restyled = new PhotoAsset
        {
            Key = storageKey,
            Name = storageKey,
            EventId = photo.EventId,
            OriginalFileName = $"{(string.IsNullOrWhiteSpace(baseName) ? photo.Id : baseName)}-restyle{ext}",
            UploadedAt = DateTime.UtcNow,
            CapturedAt = photo.CapturedAt,
            Width = width,
            Height = height,
            ProcessingStatus = ProcessingStatus.Completed,
            MoodDescription = photo.MoodDescription,
            AutoTags = photo.AutoTags.Count > 0 ? [.. photo.AutoTags, "restyled"] : ["restyled"],
            AiAnalysis = new AiAnalysis
            {
                Summary = artifact.RevisedPrompt ?? $"Artistic editorial restyle of {photo.OriginalFileName}",
                Tags = photo.AutoTags.Count > 0 ? [.. photo.AutoTags, "restyled"] : ["restyled"],
                AnalysisStyle = "restyle",
                AnalyzedAt = DateTime.UtcNow,
            }
        };
        restyled.AttachSource(photo.Id, "restyle");

        await artifact.SaveTo(restyled, ct);
        await UpdateEventPhotoCount(photo.EventId, ct);
        return restyled;
    }
}
