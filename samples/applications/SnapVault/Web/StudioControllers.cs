using System.ComponentModel.DataAnnotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Jobs;
using Koan.Storage.Model;
using Koan.Web.Attributes;
using Koan.Web.Controllers;
using Koan.Web.Sse;
using Microsoft.AspNetCore.Mvc;
using SnapVault.Domain;
using SnapVault.Initialization;

namespace SnapVault.Web;

public class RateRequest
{
    [Range(0, 5)]
    public int Rating { get; set; }
}

public class BulkPhotoRequest
{
    public List<string> PhotoIds { get; set; } = new();
    public bool IsFavorite { get; set; }
}

public class RegenerateAIAnalysisRequest
{
    public string? AnalysisStyleId { get; set; }
}

public class RenameCollectionRequest
{
    [Required]
    public string? Name { get; set; }
}

public class CollectionPhotosRequest
{
    public List<string> PhotoIds { get; set; } = new();
}

[Route("api/events"), Pagination(Mode = PaginationMode.Off), OperatorOnly]
public class EventsController : EntityController<Event>;

[Route("api/analysis-styles"), Pagination(Mode = PaginationMode.Off)]
public class AnalysisStylesController : EntityReadController<AnalysisStyle>
{
    [HttpGet("active")]
    public async Task<ActionResult<IEnumerable<AnalysisStyleDefinition>>> GetActive(CancellationToken ct = default)
        => Ok(await AnalysisCatalog.GetActiveDefinitions(ct));
}

[Route("api/collections"), Pagination(Mode = PaginationMode.Off), OperatorOnly]
public class CollectionsController(IConfiguration? configuration = null) : EntityController<Collection>
{
    private readonly int _maxPhotos = configuration?.GetValue<int?>("SnapVault:Collections:MaxPhotosPerCollection") ?? 2048;

    [HttpPut("{id}")]
    public async Task<IActionResult> Rename(string id, [FromBody] RenameCollectionRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request?.Name)) return BadRequest(new { error = "Collection name is required." });
        var col = await Collection.Mutate(
            id,
            m => m.Set(c => c.Name, request.Name.Trim()).Set(c => c.UpdatedAt, DateTime.UtcNow),
            ct);
        if (col is null) return NotFound(new { error = $"Collection '{id}' not found" });

        return Ok(new { col.Id, col.Name, photoCount = col.PhotoCount });
    }

    [HttpPost("{id}/photos")]
    public async Task<IActionResult> AddPhotos(string id, [FromBody] CollectionPhotosRequest request, CancellationToken ct = default)
    {
        if (await Collection.Get(id, ct) is not { } col) return NotFound(new { error = $"Collection '{id}' not found" });
        if (request?.PhotoIds is null || request.PhotoIds.Count == 0) return BadRequest(new { error = "photoIds is required." });

        var existing = col.PhotoIds.ToHashSet(StringComparer.Ordinal);
        var candidates = request.PhotoIds.Distinct(StringComparer.Ordinal).Where(pid => !existing.Contains(pid)).ToList();
        var foundIds = (candidates.Count == 0 ? [] : await PhotoAsset.Get(candidates, ct)).OfType<PhotoAsset>().Select(static p => p.Id).ToHashSet(StringComparer.Ordinal);
        var toAdd = candidates.Where(foundIds.Contains).ToList();

        if (col.PhotoIds.Count + toAdd.Count > _maxPhotos)
        {
            return BadRequest(new { error = $"Collection limit reached ({_maxPhotos} photos maximum).", current = col.PhotoIds.Count, limit = _maxPhotos });
        }

        if (toAdd.Count > 0)
        {
            col = await Collection.Mutate(
                id,
                m =>
                {
                    foreach (var pid in toAdd)
                    {
                        m.Append(c => c.PhotoIds, pid);
                    }

                    m.Set(c => c.UpdatedAt, DateTime.UtcNow);
                },
                ct) ?? col;
        }

        return Ok(new { collectionId = col.Id, added = toAdd.Count, totalPhotos = col.PhotoCount, limit = _maxPhotos });
    }

    [HttpPost("{id}/photos/remove")]
    public async Task<IActionResult> RemovePhotos(string id, [FromBody] CollectionPhotosRequest request, CancellationToken ct = default)
    {
        if (await Collection.Get(id, ct) is not { } col) return NotFound(new { error = $"Collection '{id}' not found" });
        if (request?.PhotoIds is null || request.PhotoIds.Count == 0) return BadRequest(new { error = "photoIds is required." });

        var removed = col.PhotoIds.RemoveAll(new HashSet<string>(request.PhotoIds).Contains);
        if (removed > 0)
        {
            col.UpdatedAt = DateTime.UtcNow;
            await col.Save(ct);
        }

        return Ok(new { collectionId = col.Id, removed, remainingPhotos = col.PhotoCount });
    }
}

[ApiController, Route("api/photos")]
public class UploadProgressController : ControllerBase
{
    [HttpGet("progress/{batchId}")]
    public IActionResult Progress(string batchId)
        => Sse.Stream(PhotoProcessingJob.StreamBatchProgressAsync(batchId, HttpContext.RequestAborted));
}

[Route("api/photos"), Pagination(Mode = PaginationMode.On, DefaultSize = 30, MaxSize = 200, DefaultSort = "-id"), OperatorOnly]
public class PhotosController : EntityReadController<PhotoAsset>
{
    private static readonly HashSet<string> AllowedExt = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png" };

    [HttpGet("stats")]
    public async Task<IActionResult> GetStats(CancellationToken ct = default)
        => Ok(new
        {
            totalPhotos = (int)await PhotoAsset.Count.Exact(ct),
            favorites = (int)await PhotoAsset.Where(p => p.IsFavorite).Count.Optimized(ct)
        });

    [HttpGet("ai-activity")]
    public IActionResult GetAiActivity() => Ok(AiActivityLog.Snapshot());

    [HttpGet("{id}/index")]
    public async Task<IActionResult> GetPhotoIndex(
        string id,
        [FromQuery] string context = "all-photos",
        [FromQuery] string? collectionId = null,
        [FromQuery] string? searchQuery = null,
        [FromQuery] double searchAlpha = 0.5,
        [FromQuery] string sortBy = "capturedAt",
        [FromQuery] string sortOrder = "desc",
        CancellationToken ct = default)
    {
        var photos = await PhotoSetSession.Materialize(
            new()
            {
                Context = context,
                CollectionId = collectionId,
                SearchQuery = searchQuery,
                SearchAlpha = searchAlpha,
                SortBy = sortBy,
                SortOrder = sortOrder
            },
            ct);
        var idx = photos.FindIndex(p => p.Id == id);
        return idx < 0
            ? NotFound(new { error = "Photo not found in current context" })
            : Ok(new { index = idx, totalCount = photos.Count, hasNext = idx < photos.Count - 1, hasPrevious = idx > 0 });
    }

    [HttpGet("filter-metadata")]
    public async Task<IActionResult> GetFilterMetadata(CancellationToken ct = default)
    {
        var all = await PhotoAsset.Select(static p => new { p.CameraModel, p.CapturedAt, p.AutoTags }).ToList(ct);
        return Ok(new
        {
            cameraModels = all.Where(p => !string.IsNullOrEmpty(p.CameraModel)).Select(p => p.CameraModel!).Distinct().OrderBy(c => c).ToList(),
            years = all.Where(p => p.CapturedAt.HasValue).Select(p => p.CapturedAt!.Value.Year).Distinct().OrderByDescending(y => y).ToList(),
            tags = all.SelectMany(p => p.AutoTags).GroupBy(t => t).OrderByDescending(g => g.Count()).Take(50).Select(g => new { tag = g.Key, count = g.Count() }).ToList()
        });
    }

    [HttpPost("upload"), RequestSizeLimit(260L * 1024 * 1024), RequestFormLimits(MultipartBodyLengthLimit = 260L * 1024 * 1024)]
    public async Task<IActionResult> Upload(CancellationToken ct)
    {
        var form = await Request.ReadFormAsync(ct);
        if (form.Files.Count == 0) return BadRequest(new { error = "No files provided." });
        if (form.Files.Count > 10) return BadRequest(new { error = "Upload at most 10 files per batch." });

        var eventId = form["eventId"].ToString() is var raw && !string.IsNullOrEmpty(raw) && raw != "auto" ? raw : null;
        var (batchId, jobs, failed) = (Guid.NewGuid().ToString("n"), new List<PhotoProcessingJob>(), new List<string>());

        foreach (var file in form.Files)
        {
            var ext = Path.GetExtension(file.FileName);
            if (string.IsNullOrEmpty(ext) || !AllowedExt.Contains(ext) || file.Length <= 0 || file.Length > 25L * 1024 * 1024)
            {
                failed.Add(file.FileName);
                continue;
            }

            try
            {
                await using var s = file.OpenReadStream();
                var mime = string.IsNullOrEmpty(file.ContentType) ? "application/octet-stream" : file.ContentType;
                jobs.Add(new()
                {
                    EventId = eventId,
                    OriginalFileName = file.FileName,
                    ContentType = mime,
                    StagingKey = (await UploadStaging.Onboard(file.FileName, s, mime)).Key,
                    BatchJobId = batchId
                });
            }
            catch
            {
                failed.Add(file.FileName);
            }
        }

        return Ok(new
        {
            jobId = batchId,
            totalQueued = jobs.Count > 0 ? (await jobs.Submit(PhotoProcessingJob.Ingest, ct)).Accepted : 0,
            totalFailed = failed.Count
        });
    }

    [HttpPost("{id}/favorite")]
    public async Task<IActionResult> ToggleFavorite(string id, CancellationToken ct = default)
    {
        if (await PhotoAsset.Get(id, ct) is not { } p) return NotFound();
        p.IsFavorite = !p.IsFavorite;
        await p.Save(ct);
        return Ok(new { p.IsFavorite });
    }

    [HttpPost("{id}/rate")]
    public async Task<IActionResult> Rate(string id, [FromBody] RateRequest request, CancellationToken ct = default)
    {
        if (request is null || request.Rating is < 0 or > 5) return BadRequest(new { error = "Rating must be between 0 and 5." });
        var updated = await PhotoAsset.Mutate(id, m => m.Set(p => p.Rating, request.Rating), ct);
        return updated is null ? NotFound() : Ok(new { updated.Rating });
    }

    [HttpPost("bulk/favorite")]
    public Task<IActionResult> BulkFavorite([FromBody] BulkPhotoRequest request, CancellationToken ct = default)
        => BulkOp(
            request,
            (p, batch, _) =>
            {
                p.IsFavorite = request!.IsFavorite;
                batch.Add(p);
                return Task.CompletedTask;
            },
            ct,
            (done, errors) => Ok(new { updated = done, failed = errors.Count, errors, request!.IsFavorite }),
            (b, token) => b.Count > 0 ? PhotoAsset.UpsertMany(b, token) : Task.FromResult(0));

    [HttpPost("bulk/delete")]
    public Task<IActionResult> BulkDelete([FromBody] BulkPhotoRequest request, CancellationToken ct = default)
        => BulkOp(
            request,
            async (p, _, token) => await p.Remove(token),
            ct,
            (done, errors) => Ok(new { deleted = done, failed = errors.Count, errors }));

    private async Task<IActionResult> BulkOp(
        BulkPhotoRequest? request,
        Func<PhotoAsset, List<PhotoAsset>, CancellationToken, Task> act,
        CancellationToken ct,
        Func<int, List<string>, IActionResult> respond,
        Func<List<PhotoAsset>, CancellationToken, Task<int>>? commit = null)
    {
        if (request?.PhotoIds is null || request.PhotoIds.Count == 0) return BadRequest(new { error = "photoIds is required." });

        return await EntityContext.Atomic(async token =>
        {
            var ids = request.PhotoIds.Distinct(StringComparer.Ordinal).ToList();
            var byId = (await PhotoAsset.Get(ids, token)).OfType<PhotoAsset>().ToDictionary(static p => p.Id, StringComparer.Ordinal);
            var (batch, errors, count) = (new List<PhotoAsset>(byId.Count), new List<string>(), 0);

            foreach (var pid in ids)
            {
                if (!byId.TryGetValue(pid, out var p))
                {
                    errors.Add($"Photo {pid} not found");
                    continue;
                }

                try
                {
                    await act(p, batch, token);
                    count++;
                }
                catch (Exception ex)
                {
                    errors.Add($"Photo {pid}: {ex.Message}");
                }
            }

            return respond(commit is not null ? await commit(batch, token) : count, errors);
        }, ct);
    }

    [HttpGet("{id}/download")]
    public async Task<IActionResult> Download(string id, CancellationToken ct = default)
        => await PhotoAsset.Get(id, ct) is not { } p
            ? NotFound()
            : File(
                await p.OpenRead(ct),
                string.IsNullOrEmpty(p.ContentType) ? "application/octet-stream" : p.ContentType!,
                string.IsNullOrEmpty(p.OriginalFileName) ? $"{id}.jpg" : p.OriginalFileName);

    [HttpPost("{id}/regenerate-ai")]
    public async Task<IActionResult> RegenerateAI(string id, CancellationToken ct = default)
    {
        if (!await PhotoAsset.Where(p => p.Id == id).Exists(ct)) return NotFound();
        await new PhotoProcessingJob { PhotoId = id }.Job.Submit(PhotoProcessingJob.Reanalyze);
        return Ok(new { message = "AI regeneration queued", photoId = id });
    }

    [HttpPost("{id}/regenerate-ai-analysis")]
    public async Task<IActionResult> RegenerateAIAnalysis(string id, [FromBody] RegenerateAIAnalysisRequest? request = null, CancellationToken ct = default)
    {
        try
        {
            return Ok(await PhotoWorkloads.RegenerateCritique(id, request?.AnalysisStyleId, ct));
        }
        catch (InvalidOperationException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    [HttpPost("{id}/restyle")]
    public async Task<IActionResult> Restyle(string id, CancellationToken ct = default)
    {
        try
        {
            return await PhotoWorkloads.Restyle(id, ct) is { } r ? Ok(r) : NotFound();
        }
        catch (InvalidOperationException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = "No image generation/editing AI provider is configured." });
        }
    }

    [HttpPost("{id}/facts/{factKey}/toggle-lock")]
    public Task<IActionResult> ToggleFactLock(string id, string factKey, CancellationToken ct = default)
        => MutateLocks(
            id,
            a =>
            {
                var key = factKey.ToLowerInvariant();
                return !a.Facts.ContainsKey(key)
                    ? BadRequest(new { error = $"Fact key '{key}' not found in analysis." })
                    : Ok(new { factKey = key, isLocked = !a.LockedFactKeys.Remove(key) && a.LockedFactKeys.Add(key), lockedFactKeys = a.LockedFactKeys.ToList() });
            },
            ct);

    [HttpPost("{id}/summary/toggle-lock")]
    public Task<IActionResult> ToggleSummaryLock(string id, CancellationToken ct = default)
        => MutateLocks(
            id,
            a =>
            {
                a.SummaryLocked = !a.SummaryLocked;
                return Ok(new { a.SummaryLocked });
            },
            ct);

    [HttpPost("{id}/facts/lock-all")]
    public Task<IActionResult> LockAllFacts(string id, CancellationToken ct = default)
        => MutateLocks(
            id,
            a =>
            {
                a.SummaryLocked = true;
                a.LockedFactKeys = new(a.Facts.Keys);
                return Ok(new { summaryLocked = a.SummaryLocked, lockedCount = a.LockedFactKeys.Count, lockedFactKeys = a.LockedFactKeys.ToList() });
            },
            ct);

    [HttpPost("{id}/facts/unlock-all")]
    public Task<IActionResult> UnlockAllFacts(string id, CancellationToken ct = default)
        => MutateLocks(
            id,
            a =>
            {
                a.SummaryLocked = false;
                a.LockedFactKeys.Clear();
                return Ok(new { summaryLocked = a.SummaryLocked, lockedFactKeys = a.LockedFactKeys.ToList() });
            },
            ct);

    private async Task<IActionResult> MutateLocks(string id, Func<AiAnalysis, IActionResult> mutate, CancellationToken ct)
    {
        if (await PhotoAsset.Get(id, ct) is not { } photo) return NotFound();
        if (photo.AiAnalysis is null) return BadRequest(new { error = "Photo has no AI analysis." });

        var result = mutate(photo.AiAnalysis);
        if (result is OkObjectResult) await photo.Save(ct);
        return result;
    }
}
