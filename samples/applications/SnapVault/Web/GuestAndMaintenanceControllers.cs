using System.Linq.Expressions;
using System.Text.Json;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Core;
using Koan.Media.Web.Routing;
using Koan.Tenancy;
using Microsoft.AspNetCore.Mvc;
using SnapVault.Domain;
using SnapVault.Initialization;

namespace SnapVault.Web;

public class ProofMarkRequest
{
    public bool? Favorite { get; set; }
    public int? Rating { get; set; }
    public bool? Selected { get; set; }
    public string? Comment { get; set; }
}

public class GalleryGrantRequest
{
    public string EventId { get; set; } = "";
    public string IdentityId { get; set; } = "";
    public string? Role { get; set; }
}

public class StorageStats
{
    public double HotTierGB { get; set; }
    public double WarmTierGB { get; set; }
    public double ColdTierGB { get; set; }
    public double TotalGB { get; set; }
    public int PhotoCount { get; set; }
    public int CacheEntries { get; set; }
    public int CacheSizeMB { get; set; }
}

[ApiController, Route("api/photosets")]
public class PhotoSetsController : ControllerBase
{
    [HttpPost("query")]
    public async Task<ActionResult<PhotoSetQueryResponse>> Query([FromBody] PhotoSetQueryRequest request, CancellationToken ct = default)
    {
        var session = !string.IsNullOrEmpty(request.SessionId) ? await PhotoSetSession.Get(request.SessionId, ct) : null;
        if (!string.IsNullOrEmpty(request.SessionId) && session == null && request.Definition == null)
        {
            return NotFound(new { error = $"Session {request.SessionId} not found" });
        }

        session ??= request.Definition != null ? await PhotoSetSession.Create(request.Definition, ct) : null;
        if (session == null) return BadRequest(new { error = "Must provide sessionId or definition" });

        var photos = (await PhotoSetSession.ExecuteQuery(session, request.StartIndex, request.Count, ct)).Select(PhotoMetadata.From).ToList();
        return Ok(new PhotoSetQueryResponse
        {
            SessionId = session.Id,
            Photos = photos,
            TotalCount = session.TotalCount,
            StartIndex = request.StartIndex,
            HasMore = request.StartIndex + photos.Count < session.TotalCount
        });
    }
}

[ApiController, Route("api/gallery")]
public class GalleryController : ControllerBase
{
    [HttpPost("grant"), OperatorOnly]
    public async Task<IActionResult> Grant([FromBody] GalleryGrantRequest request, CancellationToken ct = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.EventId) || string.IsNullOrWhiteSpace(request.IdentityId))
        {
            return BadRequest(new { error = "eventId and identityId are required." });
        }

        if (Tenant.Current?.Id is not { Length: > 0 } studio)
        {
            return BadRequest(new { error = "No studio tenant resolved for the grant." });
        }

        var result = await GalleryGrant.Grant(
            studio,
            request.EventId,
            request.IdentityId,
            string.IsNullOrWhiteSpace(request.Role) ? GalleryGrant.Template.Proofer : request.Role!,
            ct);

        return result.Grant is null
            ? BadRequest(new { outcome = result.Outcome.ToString(), error = "Gallery access could not be granted." })
            : Ok(new { outcome = result.Outcome.ToString(), eventId = result.Grant.EventId });
    }
}

[ApiController, Route("api/proofing")]
public class ProofingController : ControllerBase
{
    [HttpPost("{photoId}")]
    public async Task<IActionResult> SetMark(string photoId, [FromBody] ProofMarkRequest request, CancellationToken ct = default)
    {
        if (SnapVaultContextContributor.CurrentGrant(HttpContext) is not { } grant)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "Proofing requires an invited-guest session." });
        }

        if (request is null || (request.Favorite is null && request.Rating is null && request.Selected is null && request.Comment is null))
        {
            return BadRequest(new { error = "No mark provided." });
        }

        if (await PhotoAsset.Get(photoId, ct) is not { } photo || !string.Equals(grant.EventId, photo.EventId, StringComparison.Ordinal))
        {
            return NotFound();
        }

        if ((request.Favorite is not null || request.Rating is not null || request.Selected is not null) && !grant.Allows(GalleryGrant.Permission.Select))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "This gallery does not allow selecting." });
        }

        if (request.Comment is not null && !grant.Allows(GalleryGrant.Permission.Comment))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "This gallery does not allow comments." });
        }

        var sel = await ProofSelection.Mark(
            grant.IdentityId,
            photo.EventId,
            photoId,
            grant.StudioTenantId,
            request.Favorite,
            request.Rating is null ? null : Math.Clamp(request.Rating.Value, 0, 5),
            request.Selected,
            request.Comment,
            ct);

        return Ok(new { sel.PhotoId, sel.IsFavorite, sel.Rating, sel.IsSelected, sel.Comment });
    }

    [HttpGet("selections/{eventId}"), OperatorOnly]
    public async Task<IActionResult> Selections(string eventId, CancellationToken ct = default)
        => Tenant.Current?.Id is not { Length: > 0 } studio
            ? NotFound()
            : Ok((await ProofSelection.SelectionsForEvent(eventId, studio, ct))
                .Select(s => new { s.PhotoId, s.GuestIdentityId, s.IsFavorite, s.Rating, s.IsSelected, s.Comment }));
}

[ApiController, Route("api/maintenance"), OperatorOnly]
public class MaintenanceController(ILogger<MaintenanceController>? logger = null) : ControllerBase
{
    private const double BytesPerGB = 1024.0 * 1024 * 1024;
    private const double BytesPerMB = 1024.0 * 1024;

    [HttpGet("stats")]
    public async Task<ActionResult<StorageStats>> GetStats(CancellationToken ct = default)
    {
        var (photos, derivations) = (await PhotoAsset.All(ct), await MediaDerivation.All(ct));
        var (origBytes, derivBytes) = (photos.Sum(p => p.Size), derivations.Sum(d => d.Size));
        return Ok(new StorageStats
        {
            HotTierGB = 0,
            WarmTierGB = Math.Round(derivBytes / BytesPerGB, 2),
            ColdTierGB = Math.Round(origBytes / BytesPerGB, 2),
            TotalGB = Math.Round((origBytes + derivBytes) / BytesPerGB, 2),
            PhotoCount = photos.Count,
            CacheEntries = derivations.Count,
            CacheSizeMB = (int)Math.Round(derivBytes / BytesPerMB)
        });
    }

    [HttpPost("wipe-repository")]
    public async Task WipeRepository(CancellationToken ct = default)
    {
        Response.Headers.Append("Content-Type", "application/x-ndjson");
        Response.Headers.Append("Cache-Control", "no-cache");

        async Task Progress(int pct, string msg)
        {
            await Response.WriteAsync(JsonSerializer.Serialize(new { percentage = pct, message = msg }) + "\n", ct);
            await Response.Body.FlushAsync(ct);
        }

        try
        {
            await Progress(0, "Starting repository wipe…");
            await Progress(5, $"Deleted {await WipeAllAsync<Collection>(ct)} collection(s)");

            var photos = await PhotoAsset.All(ct);
            var deleted = 0;
            foreach (var photo in photos)
            {
                try
                {
                    await photo.Remove(ct);
                    deleted++;
                }
                catch (Exception ex)
                {
                    logger?.LogWarning(ex, "Wipe: photo {Id} failed", photo.Id);
                }

                if (deleted > 0 && (deleted % 10 == 0 || deleted == photos.Count))
                {
                    await Progress(5 + (int)(deleted / (double)Math.Max(photos.Count, 1) * 55), $"Deleting photos… {deleted}/{photos.Count}");
                }
            }

            await Progress(60, $"Deleted {deleted} photo(s)");
            await Progress(70, $"Deleted {await WipeAllAsync<Event>(ct)} event(s)");
            await Progress(85, $"Deleted {await WipeAllAsync<PhotoProcessingJob>(ct)} job(s)");
            await WipeAllAsync<PhotoSetSession>(ct);

            foreach (var d in await MediaDerivation.All(ct))
            {
                try
                {
                    await d.Delete(ct);
                }
                catch
                {
                }

                try
                {
                    await d.Remove(ct);
                }
                catch
                {
                }
            }

            await Progress(92, "Cleared sessions and render cache");

            if (Tenant.Current?.Id is { Length: > 0 } studio)
            {
                await WipeWhereAsync<GalleryGrant>(g => g.StudioTenantId == studio, ct);
                await WipeWhereAsync<ProofSelection>(p => p.StudioTenantId == studio, ct);
            }

            await Progress(100, "Repository wiped successfully");
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Repository wipe failed");
            await Progress(-1, "Error: the wipe did not complete. See the server logs.");
        }
    }

    private async Task<long> WipeAllAsync<TEntity>(CancellationToken ct) where TEntity : class, IEntity<string>
    {
        try
        {
            return await Data<TEntity, string>.RemoveAll(RemoveStrategy.Optimized, ct);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Wipe: {Entity} failed", typeof(TEntity).Name);
            return 0;
        }
    }

    private static async Task WipeWhereAsync<TEntity>(Expression<Func<TEntity, bool>> predicate, CancellationToken ct) where TEntity : class, IEntity<string>
    {
        foreach (var item in await Data<TEntity, string>.Query(predicate, ct))
        {
            try
            {
                await Data<TEntity, string>.Delete(item.Id, ct);
            }
            catch
            {
            }
        }
    }
}
