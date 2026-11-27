using System.Linq.Expressions;
using System.Text.Json;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Core;
using Koan.Media.Web.Routing;
using Koan.Tenancy;
using Microsoft.AspNetCore.Mvc;
using SnapVault.Initialization;
using SnapVault.Models;

namespace SnapVault.Controllers;

/// <summary>
/// Operator-only storage statistics and destructive studio wipe. Both inherit ambient tenant isolation.
/// </summary>
[ApiController]
[Route("api/maintenance")]
[OperatorOnly]
public sealed class MaintenanceController : ControllerBase
{
    private const double BytesPerGB = 1024.0 * 1024 * 1024;
    private const double BytesPerMB = 1024.0 * 1024;

    private readonly ILogger<MaintenanceController> _logger;

    public MaintenanceController(ILogger<MaintenanceController> logger) => _logger = logger;

    [HttpGet("stats")]
    public async Task<ActionResult<StorageStats>> GetStats(CancellationToken ct = default)
    {
        var photos = await PhotoAsset.All(ct);
        var derivations = await MediaDerivation.All(ct);

        var originalBytes = photos.Sum(p => p.Size);
        var derivationBytes = derivations.Sum(d => d.Size);

        return Ok(new StorageStats
        {
            HotTierGB = 0,
            WarmTierGB = Math.Round(derivationBytes / BytesPerGB, 2),
            ColdTierGB = Math.Round(originalBytes / BytesPerGB, 2),
            TotalGB = Math.Round((originalBytes + derivationBytes) / BytesPerGB, 2),
            PhotoCount = photos.Count,
            CacheEntries = derivations.Count,
            CacheSizeMB = (int)Math.Round(derivationBytes / BytesPerMB),
        });
    }

    [HttpPost("wipe-repository")]
    public async Task WipeRepository(CancellationToken ct = default)
    {
        Response.Headers.Append("Content-Type", "application/x-ndjson");
        Response.Headers.Append("Cache-Control", "no-cache");

        async Task Progress(int percentage, string message)
        {
            await Response.WriteAsync(JsonSerializer.Serialize(new { percentage, message }) + "\n", ct);
            await Response.Body.FlushAsync(ct);
        }

        try
        {
            await Progress(0, "Starting repository wipe…");

            // 1. Collections first so per-photo AfterRemove finds an empty set.
            var collectionsDeleted = await WipeAllAsync<Collection>(ct);
            await Progress(5, $"Deleted {collectionsDeleted} collection(s)");

            // 2. Photos (per-item Remove fires AfterRemove to reclaim original blobs + derivations).
            var photos = await PhotoAsset.All(ct);
            var totalPhotos = photos.Count;
            var deletedPhotos = 0;
            foreach (var photo in photos)
            {
                try
                {
                    await photo.Remove(ct);
                    deletedPhotos++;
                }
                catch (Exception ex) { _logger.LogWarning(ex, "Wipe: failed to delete photo {PhotoId}", photo.Id); }

                if (deletedPhotos > 0 && (deletedPhotos % 10 == 0 || deletedPhotos == totalPhotos))
                    await Progress(5 + (int)(deletedPhotos / (double)Math.Max(totalPhotos, 1) * 55),
                        $"Deleting photos… {deletedPhotos}/{totalPhotos}");
            }
            await Progress(60, $"Deleted {deletedPhotos} photo(s)");

            // 3-5. Hookless tenant-scoped entity sweeps.
            var eventsDeleted = await WipeAllAsync<Event>(ct);
            await Progress(70, $"Deleted {eventsDeleted} event(s)");

            var jobsDeleted = await WipeAllAsync<PhotoProcessingJob>(ct);
            await Progress(85, $"Deleted {jobsDeleted} job(s)");

            await WipeAllAsync<PhotoSetSession>(ct);

            var leftoverDerivations = await MediaDerivation.All(ct);
            foreach (var derivation in leftoverDerivations)
            {
                try { await derivation.Delete(ct); } catch { /* blob best-effort */ }
                try { await derivation.Remove(ct); } catch (Exception ex) { _logger.LogWarning(ex, "Wipe: failed to delete derivation {DerivationId}", derivation.Id); }
            }
            await Progress(92, "Cleared sessions and render cache");

            // [HostScoped] guest-lifecycle rows keyed explicitly by StudioTenantId.
            var studioTenantId = Tenant.Current?.Id;
            if (!string.IsNullOrEmpty(studioTenantId))
            {
                var grants = await WipeWhereAsync<GalleryGrant>(g => g.StudioTenantId == studioTenantId, ct);
                var selections = await WipeWhereAsync<ProofSelection>(p => p.StudioTenantId == studioTenantId, ct);
                _logger.LogWarning("Wipe: cleared {Grants} grants and {Selections} selections for studio {Studio}",
                    grants, selections, studioTenantId);
            }

            await Progress(100, "Repository wiped successfully");
            _logger.LogWarning("Repository wiped: {Photos} photos, {Events} events, {Collections} collections, {Jobs} jobs",
                deletedPhotos, eventsDeleted, collectionsDeleted, jobsDeleted);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Repository wipe failed");
            await Progress(-1, "Error: the wipe did not complete. See the server logs.");
        }
    }

    private async Task<long> WipeAllAsync<TEntity>(CancellationToken ct)
        where TEntity : class, IEntity<string>
    {
        try { return await Data<TEntity, string>.RemoveAll(RemoveStrategy.Optimized, ct); }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Wipe: failed to remove all {Entity}", typeof(TEntity).Name);
            return 0;
        }
    }

    private async Task<int> WipeWhereAsync<TEntity>(Expression<Func<TEntity, bool>> predicate, CancellationToken ct)
        where TEntity : class, IEntity<string>
    {
        var items = await Data<TEntity, string>.Query(predicate, ct);
        var removed = 0;
        foreach (var item in items)
        {
            try { if (await Data<TEntity, string>.Delete(item.Id, ct)) removed++; }
            catch (Exception ex) { _logger.LogWarning(ex, "Wipe: failed to delete {Entity} {Id}", typeof(TEntity).Name, item.Id); }
        }
        return removed;
    }
}

/// <summary>Storage stats shape the settings page reads (fields are camelCased on the wire).</summary>
public sealed class StorageStats
{
    public double HotTierGB { get; set; }
    public double WarmTierGB { get; set; }
    public double ColdTierGB { get; set; }
    public double TotalGB { get; set; }
    public int PhotoCount { get; set; }
    public int CacheEntries { get; set; }
    public int CacheSizeMB { get; set; }
}
