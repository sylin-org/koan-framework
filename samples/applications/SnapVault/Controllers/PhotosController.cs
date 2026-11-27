using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Jobs;
using Koan.Storage.Model;
using Koan.Web.Attributes;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SnapVault.Initialization;
using SnapVault.Models;
using SnapVault.Services;

namespace SnapVault.Controllers;

/// <summary>
/// Studio photo API. <see cref="EntityReadController{PhotoAsset}"/> supplies read-only entity endpoints (photos
/// enter via <c>/upload</c> and leave via <c>/bulk/delete</c>); custom actions express navigation, facets, studio
/// mutations, durable reanalysis, and AI restyling.
/// </summary>
[Route("api/photos")]
[Pagination(Mode = PaginationMode.On, DefaultSize = 30, MaxSize = 200, DefaultSort = "-id")]
[OperatorOnly]
public sealed class PhotosController : EntityReadController<PhotoAsset>
{
    private const int MaxFilesPerBatch = 10;
    private const long MaxFileBytes = 25L * 1024 * 1024;
    private static readonly HashSet<string> AllowedExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png" };

    private readonly PhotoSetService _photoSets;
    private readonly PhotoProcessingService _processing;

    public PhotosController(PhotoSetService photoSets, PhotoProcessingService processing)
    {
        _photoSets = photoSets;
        _processing = processing;
    }

    /// <summary>Library totals independent of the current page.</summary>
    [HttpGet("stats")]
    public async Task<ActionResult<PhotoStats>> GetStats(CancellationToken ct = default)
    {
        var total = await PhotoAsset.Count.Exact(ct);
        var favorites = await PhotoAsset.Count.Where(p => p.IsFavorite, ct: ct);
        return Ok(new PhotoStats { TotalPhotos = (int)total, Favorites = (int)favorites });
    }

    /// <summary>A photo's position within the same sorted context used by the gallery.</summary>
    [HttpGet("{id}/index")]
    public async Task<ActionResult<PhotoIndexResponse>> GetPhotoIndex(
        string id,
        [FromQuery] string context = "all-photos",
        [FromQuery] string? collectionId = null,
        [FromQuery] string? searchQuery = null,
        [FromQuery] double searchAlpha = 0.5,
        [FromQuery] string sortBy = "capturedAt",
        [FromQuery] string sortOrder = "desc",
        CancellationToken ct = default)
    {
        var def = new PhotoSetDefinition
        {
            Context = context,
            CollectionId = collectionId,
            SearchQuery = searchQuery,
            SearchAlpha = searchAlpha,
            SortBy = sortBy,
            SortOrder = sortOrder,
        };
        var photos = await _photoSets.MaterializeContext(def, ct);
        var index = photos.FindIndex(p => p.Id == id);
        if (index < 0)
            return NotFound(new { error = "Photo not found in current context" });

        return Ok(new PhotoIndexResponse
        {
            Index = index,
            TotalCount = photos.Count,
            HasNext = index < photos.Count - 1,
            HasPrevious = index > 0,
        });
    }

    /// <summary>Distinct camera/year facets and the 50 most frequent tags.</summary>
    [HttpGet("filter-metadata")]
    public async Task<ActionResult<FilterMetadata>> GetFilterMetadata(CancellationToken ct = default)
    {
        var all = await PhotoAsset.All(ct);
        return Ok(new FilterMetadata
        {
            CameraModels = all.Where(p => !string.IsNullOrEmpty(p.CameraModel)).Select(p => p.CameraModel!).Distinct().OrderBy(c => c).ToList(),
            Years = all.Where(p => p.CapturedAt.HasValue).Select(p => p.CapturedAt!.Value.Year).Distinct().OrderByDescending(y => y).ToList(),
            Tags = all.SelectMany(p => p.AutoTags).GroupBy(t => t).OrderByDescending(g => g.Count()).Take(50)
                      .Select(g => new TagInfo(g.Key, g.Count())).ToList(),
        });
    }

    /// <summary>Streams raw uploads to crash-safe staging and submits one durable job per file.</summary>
    [HttpPost("upload")]
    [RequestSizeLimit(260L * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 260L * 1024 * 1024)]
    public async Task<IActionResult> Upload(CancellationToken ct)
    {
        var form = await Request.ReadFormAsync(ct);
        if (form.Files.Count == 0)
            return BadRequest(new { error = "No files provided." });
        if (form.Files.Count > MaxFilesPerBatch)
            return BadRequest(new { error = $"Upload at most {MaxFilesPerBatch} files per batch." });

        var eventIdRaw = form["eventId"].ToString();
        var eventId = string.IsNullOrEmpty(eventIdRaw) || eventIdRaw == "auto" ? null : eventIdRaw;

        var batchId = Guid.NewGuid().ToString("n");
        var jobs = new List<PhotoProcessingJob>();
        var failed = new List<string>();

        foreach (var file in form.Files)
        {
            var ext = Path.GetExtension(file.FileName);
            if (string.IsNullOrEmpty(ext) || !AllowedExtensions.Contains(ext) || file.Length <= 0 || file.Length > MaxFileBytes)
            {
                failed.Add(file.FileName);
                continue;
            }

            try
            {
                await using var stream = file.OpenReadStream();
                var contentType = string.IsNullOrEmpty(file.ContentType) ? "application/octet-stream" : file.ContentType;
                var staged = await UploadStaging.Onboard(file.FileName, stream, contentType);
                jobs.Add(new PhotoProcessingJob
                {
                    EventId = eventId,
                    OriginalFileName = file.FileName,
                    ContentType = contentType,
                    StagingKey = staged.Key,
                    BatchJobId = batchId,
                });
            }
            catch (Exception)
            {
                failed.Add(file.FileName);
            }
        }

        long totalQueued = 0;
        if (jobs.Count > 0)
        {
            var submission = await jobs.Submit(PhotoProcessingJob.Ingest, ct);
            totalQueued = submission.Accepted;
        }

        return Ok(new { jobId = batchId, totalQueued, totalFailed = failed.Count });
    }

    /// <summary>Toggle favorite and return the new state.</summary>
    [HttpPost("{id}/favorite")]
    public async Task<IActionResult> ToggleFavorite(string id, CancellationToken ct = default)
    {
        var photo = await PhotoAsset.Get(id, ct);
        if (photo is null) return NotFound();
        photo.IsFavorite = !photo.IsFavorite;
        await photo.Save(ct);
        return Ok(new { photo.IsFavorite });
    }

    /// <summary>Set a zero-to-five studio rating.</summary>
    [HttpPost("{id}/rate")]
    public async Task<IActionResult> Rate(string id, [FromBody] RateRequest request, CancellationToken ct = default)
    {
        if (request is null || request.Rating < 0 || request.Rating > 5)
            return BadRequest(new { error = "Rating must be between 0 and 5." });

        var photo = await PhotoAsset.Get(id, ct);
        if (photo is null) return NotFound();
        photo.Rating = request.Rating;
        await photo.Save(ct);
        return Ok(new { photo.Rating });
    }

    /// <summary>Favorite or unfavorite a set; batch-fetched and batch-saved.</summary>
    [HttpPost("bulk/favorite")]
    public async Task<IActionResult> BulkFavorite([FromBody] BulkPhotoRequest request, CancellationToken ct = default)
    {
        if (request?.PhotoIds is null || request.PhotoIds.Count == 0)
            return BadRequest(new { error = "photoIds is required." });

        var ids = request.PhotoIds.Distinct(StringComparer.Ordinal).ToList();
        var loaded = await PhotoAsset.Get(ids, ct);
        var byId = loaded.OfType<PhotoAsset>().ToDictionary(static p => p.Id, StringComparer.Ordinal);

        var toUpdate = new List<PhotoAsset>(byId.Count);
        var errors = new List<string>();
        foreach (var photoId in ids)
        {
            if (!byId.TryGetValue(photoId, out var photo))
            {
                errors.Add($"Photo {photoId} not found");
                continue;
            }
            photo.IsFavorite = request.IsFavorite;
            toUpdate.Add(photo);
        }

        var updated = toUpdate.Count > 0 ? await PhotoAsset.UpsertMany(toUpdate, ct) : 0;
        return Ok(new { updated, failed = errors.Count, errors, request.IsFavorite });
    }

    /// <summary>Bulk delete: batch-fetches targets and deletes each so AfterRemove cleanup fires.</summary>
    [HttpPost("bulk/delete")]
    public async Task<IActionResult> BulkDelete([FromBody] BulkPhotoRequest request, CancellationToken ct = default)
    {
        if (request?.PhotoIds is null || request.PhotoIds.Count == 0)
            return BadRequest(new { error = "photoIds is required." });

        var ids = request.PhotoIds.Distinct(StringComparer.Ordinal).ToList();
        var loaded = await PhotoAsset.Get(ids, ct);
        var byId = loaded.OfType<PhotoAsset>().ToDictionary(static p => p.Id, StringComparer.Ordinal);

        var deleted = 0;
        var errors = new List<string>();
        foreach (var photoId in ids)
        {
            if (!byId.TryGetValue(photoId, out var photo))
            {
                errors.Add($"Photo {photoId} not found");
                continue;
            }
            try
            {
                await photo.Remove(ct);
                deleted++;
            }
            catch (Exception ex) { errors.Add($"Photo {photoId}: {ex.Message}"); }
        }

        return Ok(new { deleted, failed = errors.Count, errors });
    }

    /// <summary>Download the full-resolution original as an attachment.</summary>
    [HttpGet("{id}/download")]
    public async Task<IActionResult> Download(string id, CancellationToken ct = default)
    {
        var photo = await PhotoAsset.Get(id, ct);
        if (photo is null) return NotFound();

        var stream = await photo.OpenRead(ct);
        var fileName = string.IsNullOrEmpty(photo.OriginalFileName) ? $"{id}.jpg" : photo.OriginalFileName;
        var contentType = string.IsNullOrEmpty(photo.ContentType) ? "application/octet-stream" : photo.ContentType!;
        return File(stream, contentType, fileName);
    }

    /// <summary>Submit durable reanalysis for a photo.</summary>
    [HttpPost("{id}/regenerate-ai")]
    public async Task<IActionResult> RegenerateAI(string id, CancellationToken ct = default)
    {
        var photo = await PhotoAsset.Get(id, ct);
        if (photo is null) return NotFound();

        await new PhotoProcessingJob { PhotoId = id }.Job.Submit(PhotoProcessingJob.Reanalyze);
        return Ok(new { message = "AI regeneration queued", photoId = id });
    }

    /// <summary>Regenerate analysis synchronously while preserving locked facts and summary.</summary>
    [HttpPost("{id}/regenerate-ai-analysis")]
    public async Task<IActionResult> RegenerateAIAnalysis(string id, [FromBody] RegenerateAIAnalysisRequest? request = null, CancellationToken ct = default)
    {
        try
        {
            var photo = await _processing.RegenerateAIAnalysis(id, request?.AnalysisStyleId, ct);
            return Ok(photo);
        }
        catch (InvalidOperationException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    /// <summary>Generate an artistic editorial restyle using the PhotoRestyle AiImage workload.</summary>
    [HttpPost("{id}/restyle")]
    public async Task<IActionResult> Restyle(string id, CancellationToken ct = default)
    {
        try
        {
            var restyled = await _processing.RestylePhoto(id, ct);
            return restyled is null ? NotFound() : Ok(restyled);
        }
        catch (InvalidOperationException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { error = "No image generation/editing AI provider is configured." });
        }
    }

    /// <summary>Toggle a lowercase fact key's lock.</summary>
    [HttpPost("{id}/facts/{factKey}/toggle-lock")]
    public Task<IActionResult> ToggleFactLock(string id, string factKey, CancellationToken ct = default) =>
        MutateAnalysisLocks(id, analysis =>
        {
            var key = factKey.ToLowerInvariant();
            if (!analysis.Facts.ContainsKey(key))
                return BadRequest(new { error = $"Fact key '{key}' not found in analysis." });

            var isLocked = analysis.LockedFactKeys.Remove(key)
                ? false
                : analysis.LockedFactKeys.Add(key);
            return Ok(new { factKey = key, isLocked, lockedFactKeys = analysis.LockedFactKeys.ToList() });
        }, ct);

    /// <summary>Toggle the summary lock.</summary>
    [HttpPost("{id}/summary/toggle-lock")]
    public Task<IActionResult> ToggleSummaryLock(string id, CancellationToken ct = default) =>
        MutateAnalysisLocks(id, analysis =>
        {
            analysis.SummaryLocked = !analysis.SummaryLocked;
            return Ok(new { analysis.SummaryLocked });
        }, ct);

    /// <summary>Lock the summary and every fact.</summary>
    [HttpPost("{id}/facts/lock-all")]
    public Task<IActionResult> LockAllFacts(string id, CancellationToken ct = default) =>
        MutateAnalysisLocks(id, analysis =>
        {
            analysis.SummaryLocked = true;
            analysis.LockedFactKeys = new HashSet<string>(analysis.Facts.Keys);
            return Ok(new
            {
                summaryLocked = analysis.SummaryLocked,
                lockedCount = analysis.LockedFactKeys.Count,
                lockedFactKeys = analysis.LockedFactKeys.ToList()
            });
        }, ct);

    /// <summary>Unlock the summary and every fact.</summary>
    [HttpPost("{id}/facts/unlock-all")]
    public Task<IActionResult> UnlockAllFacts(string id, CancellationToken ct = default) =>
        MutateAnalysisLocks(id, analysis =>
        {
            analysis.SummaryLocked = false;
            analysis.LockedFactKeys.Clear();
            return Ok(new { summaryLocked = analysis.SummaryLocked, lockedFactKeys = analysis.LockedFactKeys.ToList() });
        }, ct);

    private async Task<IActionResult> MutateAnalysisLocks(string id, Func<AiAnalysis, IActionResult> mutate, CancellationToken ct)
    {
        var photo = await PhotoAsset.Get(id, ct);
        if (photo is null) return NotFound();
        if (photo.AiAnalysis is null) return BadRequest(new { error = "Photo has no AI analysis." });

        var result = mutate(photo.AiAnalysis);
        if (result is OkObjectResult)
            await photo.Save(ct);
        return result;
    }
}
