using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using Koan.Data.Core;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Model;
using Koan.Data.Core.Transactions;
using Koan.Storage.Model;

namespace Koan.Media.Web.Routing;

/// <summary>
/// Post-commit garbage collector that removes cached <see cref="MediaDerivation"/> rows
/// when a non-soft-deleted <see cref="MediaEntity"/> is removed or when <see cref="MediaRef"/>
/// properties on an <see cref="Entity"/> are replaced or removed. Deleting the
/// <see cref="MediaDerivation"/> rows triggers <c>StorageBlobGcContributor</c> to delete their
/// physical derived blobs.
/// </summary>
internal sealed class MediaDerivationGcContributor : IEntityLifecycleContributor
{
    private static readonly ConcurrentDictionary<Type, Func<object, IReadOnlyList<MediaRef>>?> Extractors = new();

    public bool AppliesTo(Koan.Data.Core.Model.EntityDescriptor entity)
        => typeof(MediaEntity).IsAssignableFrom(entity.EntityType)
           || HasMediaRefMembers(entity.EntityType);

    public void Configure<TEntity>(EntityLifecycleBuilder<TEntity> lifecycle) where TEntity : class
    {
        if (typeof(MediaEntity).IsAssignableFrom(typeof(TEntity)))
        {
            lifecycle.AfterRemove(async ctx =>
            {
                if (IsSoftDelete(typeof(TEntity))) return;
                if (ctx.Current is not MediaEntity media || string.IsNullOrWhiteSpace(media.Id)) return;

                var sourceId = media.Id;
                await SchedulePostCommit(ctx.CancellationToken, async token =>
                {
                    var rows = await Data<MediaDerivation, string>
                        .Query(d => d.SourceMediaId == sourceId, token)
                        .ConfigureAwait(false);
                    if (rows.Count > 0)
                    {
                        await Data<MediaDerivation, string>
                            .DeleteMany(rows.Select(static d => d.Id), token)
                            .ConfigureAwait(false);
                    }
                }).ConfigureAwait(false);
            });
        }

        if (HasMediaRefMembers(typeof(TEntity)))
        {
            lifecycle.AfterUpsert(async ctx =>
            {
                if (ctx.Prior is null) return;

                var oldRefs = ExtractMediaRefs(ctx.Prior);
                if (oldRefs.Count == 0) return;

                var newRefs = ExtractMediaRefs(ctx.Current);
                var retained = new HashSet<(string Container, string Key)>();
                foreach (var item in newRefs)
                {
                    retained.Add((item.Container ?? "", item.Key));
                }

                var orphaned = DeduplicateUnretained(oldRefs, retained);
                if (orphaned.Count == 0) return;

                await DeleteDerivationsAfterCommit(orphaned, ctx.CancellationToken).ConfigureAwait(false);
            });

            lifecycle.AfterRemove(async ctx =>
            {
                if (IsSoftDelete(typeof(TEntity))) return;

                var refs = ExtractMediaRefs(ctx.Current);
                if (refs.Count == 0) return;

                var unique = DeduplicateUnretained(refs, retained: null);
                if (unique.Count == 0) return;

                await DeleteDerivationsAfterCommit(unique, ctx.CancellationToken).ConfigureAwait(false);
            });
        }
    }

    private static List<MediaRef> DeduplicateUnretained(
        IReadOnlyList<MediaRef> candidates,
        HashSet<(string Container, string Key)>? retained)
    {
        var result = new List<MediaRef>();
        var seen = new HashSet<(string Container, string Key)>();
        foreach (var item in candidates)
        {
            var identity = (item.Container ?? "", item.Key);
            if (retained is not null && retained.Contains(identity)) continue;
            if (seen.Add(identity)) result.Add(item);
        }

        return result;
    }

    private static Task DeleteDerivationsAfterCommit(IReadOnlyList<MediaRef> mediaRefs, CancellationToken ct)
    {
        var sourceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in mediaRefs)
        {
            sourceIds.Add(MediaRefSource.EncodeId(item.Container, item.Key));
            if (!string.IsNullOrWhiteSpace(item.Container))
            {
                sourceIds.Add(MediaRefSource.EncodeId(null, item.Key));
            }
        }

        var targets = sourceIds.ToArray();
        return SchedulePostCommit(ct, async token =>
        {
            foreach (var sourceId in targets)
            {
                var rows = await Data<MediaDerivation, string>
                    .Query(d => d.SourceMediaId == sourceId, token)
                    .ConfigureAwait(false);
                if (rows.Count > 0)
                {
                    await Data<MediaDerivation, string>
                        .DeleteMany(rows.Select(static d => d.Id), token)
                        .ConfigureAwait(false);
                }
            }
        });
    }

    private static Task SchedulePostCommit(CancellationToken ct, Func<CancellationToken, Task> work)
    {
        if (EntityContext.UncommittedScope is { } uncommitted)
        {
            uncommitted.AfterCommitWithContext(work);
            return Task.CompletedTask;
        }

        return work(ct);
    }

    private static bool IsSoftDelete(Type entityType)
        => EntityDescriptor.TryFor(entityType, out var descriptor) && descriptor.IsSoftDelete;

    private static bool HasMediaRefMembers(Type entityType)
        => GetExtractor(entityType) is not null;

    private static IReadOnlyList<MediaRef> ExtractMediaRefs(object entity)
    {
        var extractor = GetExtractor(entity.GetType());
        return extractor is null ? [] : extractor(entity);
    }

    private static Func<object, IReadOnlyList<MediaRef>>? GetExtractor(Type entityType)
        => Extractors.GetOrAdd(entityType, static t => BuildExtractor(t));

    private static Func<object, IReadOnlyList<MediaRef>>? BuildExtractor(Type entityType)
    {
        var singleGetters = new List<Func<object, BlobRef?>>();
        var collectionGetters = new List<Func<object, IEnumerable<BlobRef>?>>();

        foreach (var prop in entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!prop.CanRead || prop.GetIndexParameters().Length > 0) continue;

            if (typeof(MediaRef).IsAssignableFrom(prop.PropertyType)
                || typeof(BlobRef).IsAssignableFrom(prop.PropertyType))
            {
                singleGetters.Add(CompileGetter<BlobRef>(entityType, prop));
            }
            else if (typeof(IEnumerable<MediaRef>).IsAssignableFrom(prop.PropertyType)
                || typeof(IEnumerable<BlobRef>).IsAssignableFrom(prop.PropertyType))
            {
                collectionGetters.Add(CompileGetter<IEnumerable<BlobRef>>(entityType, prop));
            }
        }

        if (singleGetters.Count == 0 && collectionGetters.Count == 0)
            return null;

        var singles = singleGetters.ToArray();
        var collections = collectionGetters.ToArray();

        return entity =>
        {
            var results = new List<MediaRef>();
            for (var i = 0; i < singles.Length; i++)
            {
                if (singles[i](entity) is MediaRef item && !string.IsNullOrWhiteSpace(item.Key))
                    results.Add(item);
            }

            for (var i = 0; i < collections.Length; i++)
            {
                var seq = collections[i](entity);
                if (seq is null) continue;
                foreach (var entry in seq)
                {
                    if (entry is MediaRef item && !string.IsNullOrWhiteSpace(item.Key))
                        results.Add(item);
                }
            }

            return results;
        };
    }

    private static Func<object, TResult?> CompileGetter<TResult>(Type entityType, PropertyInfo prop)
        where TResult : class
    {
        var param = Expression.Parameter(typeof(object), "entity");
        var cast = Expression.Convert(param, entityType);
        var access = Expression.Property(cast, prop);
        var asResult = Expression.TypeAs(access, typeof(TResult));
        return Expression.Lambda<Func<object, TResult?>>(asResult, param).Compile();
    }
}
