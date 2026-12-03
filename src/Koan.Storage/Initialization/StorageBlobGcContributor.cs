using System.Reflection;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Model;
using Koan.Data.Core.Transactions;
using Koan.Storage.Abstractions;
using Koan.Storage.Keys;
using Koan.Storage.Model;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Koan.Storage.Initialization;

/// <summary>
/// Post-commit garbage collector for physical blobs owned by <see cref="StorageEntity"/> rows
/// and <see cref="BlobRef"/> / <see cref="IEnumerable{BlobRef}"/> entity properties.
/// </summary>
internal sealed class StorageBlobGcContributor : IEntityLifecycleContributor
{
    private const string MediaDerivationTypeName = "Koan.Media.Web.Routing.MediaDerivation";

    private static readonly MethodInfo ConfigureStorageEntityMethod = typeof(StorageBlobGcContributor)
        .GetMethod(nameof(ConfigureStorageEntity), BindingFlags.Instance | BindingFlags.NonPublic)!;

    private readonly IServiceProvider _services;
    private readonly ILogger<StorageBlobGcContributor>? _logger;

    public StorageBlobGcContributor(
        IServiceProvider services,
        ILogger<StorageBlobGcContributor>? logger = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _logger = logger;
    }

    public bool AppliesTo(Koan.Data.Core.Model.EntityDescriptor entity)
        => typeof(StorageEntity).IsAssignableFrom(entity.EntityType)
           || BlobRefInspector.HasBlobRefMembers(entity.EntityType);

    public void Configure<TEntity>(EntityLifecycleBuilder<TEntity> lifecycle) where TEntity : class
    {
        if (typeof(StorageEntity).IsAssignableFrom(typeof(TEntity)))
        {
            ConfigureStorageEntityMethod
                .MakeGenericMethod(typeof(TEntity))
                .Invoke(this, [lifecycle]);
        }

        if (BlobRefInspector.HasBlobRefMembers(typeof(TEntity)))
        {
            ConfigureBlobRefOwner(lifecycle);
        }
    }

    private void ConfigureStorageEntity<TEntity>(EntityLifecycleBuilder<TEntity> lifecycle)
        where TEntity : StorageEntity
    {
        lifecycle.AfterRemove(async ctx =>
        {
            if (IsSoftDelete(typeof(TEntity))) return;

            var entity = ctx.Current;
            var key = entity.Key;
            if (string.IsNullOrWhiteSpace(key)) return;

            var id = entity.Id;
            var overrideContainer = string.IsNullOrWhiteSpace(entity.Container) ? null : entity.Container;
            var (profile, container) = StorageEntity.ResolveBinding(typeof(TEntity), overrideContainer);
            var isMediaDerivation = string.Equals(
                typeof(TEntity).FullName,
                MediaDerivationTypeName,
                StringComparison.Ordinal);

            await SchedulePostCommit(ctx.CancellationToken, async token =>
            {
                using var scope = StorageScope.For(typeof(TEntity));
                if (!isMediaDerivation)
                {
                    var siblings = await Data<TEntity, string>
                        .Query(e => e.Key == key && e.Id != id, token)
                        .ConfigureAwait(false);
                    if (siblings.Count > 0) return;
                }

                await DeleteBlobBestEffort(profile, container, key, token).ConfigureAwait(false);
            }).ConfigureAwait(false);
        });
    }

    private void ConfigureBlobRefOwner<TEntity>(EntityLifecycleBuilder<TEntity> lifecycle)
        where TEntity : class
    {
        lifecycle.AfterUpsert(async ctx =>
        {
            if (ctx.Prior is null) return;

            var oldRefs = BlobRefInspector.ExtractBlobRefs(ctx.Prior);
            if (oldRefs.Count == 0) return;

            var newRefs = BlobRefInspector.ExtractBlobRefs(ctx.Current);
            var retained = new HashSet<(string Container, string Key)>();
            foreach (var item in newRefs)
            {
                retained.Add((item.Container ?? "", item.Key));
            }

            var orphaned = new List<BlobRef>();
            var seen = new HashSet<(string Container, string Key)>();
            foreach (var item in oldRefs)
            {
                var identity = (item.Container ?? "", item.Key);
                if (!retained.Contains(identity) && seen.Add(identity))
                {
                    orphaned.Add(item);
                }
            }

            if (orphaned.Count == 0) return;

            await DeleteBlobsAfterCommit<TEntity>(orphaned, ctx.CancellationToken).ConfigureAwait(false);
        });

        lifecycle.AfterRemove(async ctx =>
        {
            if (IsSoftDelete(typeof(TEntity))) return;

            var refs = BlobRefInspector.ExtractBlobRefs(ctx.Current);
            if (refs.Count == 0) return;

            var unique = new List<BlobRef>();
            var seen = new HashSet<(string Container, string Key)>();
            foreach (var item in refs)
            {
                if (seen.Add((item.Container ?? "", item.Key)))
                {
                    unique.Add(item);
                }
            }

            if (unique.Count == 0) return;

            await DeleteBlobsAfterCommit<TEntity>(unique, ctx.CancellationToken).ConfigureAwait(false);
        });
    }

    private Task DeleteBlobsAfterCommit<TEntity>(IReadOnlyList<BlobRef> blobs, CancellationToken ct)
    {
        var (defaultProfile, defaultContainer) = StorageEntity.ResolveBinding(typeof(TEntity));
        return SchedulePostCommit(ct, async token =>
        {
            using var scope = StorageScope.For(typeof(TEntity));
            foreach (var blob in blobs)
            {
                var container = string.IsNullOrWhiteSpace(blob.Container) ? defaultContainer : blob.Container!;
                await DeleteBlobBestEffort(defaultProfile, container, blob.Key, token).ConfigureAwait(false);
            }
        });
    }

    private Task SchedulePostCommit(CancellationToken ct, Func<CancellationToken, Task> work)
    {
        if (EntityContext.UncommittedScope is { } uncommitted)
        {
            uncommitted.AfterCommitWithContext(work);
            return Task.CompletedTask;
        }

        return work(ct);
    }

    private async Task DeleteBlobBestEffort(string profile, string container, string key, CancellationToken ct)
    {
        var storage = _services.GetService<IStorageService>();
        if (storage is null) return;

        try
        {
            await storage.Delete(profile, container, key, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex,
                "StorageBlobGcContributor failed to delete orphaned blob '{Container}/{Key}' on profile '{Profile}'.",
                container, key, profile);
        }
    }

    private static bool IsSoftDelete(Type entityType)
        => EntityDescriptor.TryFor(entityType, out var descriptor) && descriptor.IsSoftDelete;
}
