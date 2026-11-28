using System.Diagnostics;
using Koan.Core.Diagnostics;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Core.Model;

namespace Koan.Data.Core;

/// <summary>Result of running <see cref="EntitySchemaStatics{TEntity}.Backfill"/>.</summary>
public readonly record struct SchemaBackfillResult(
    long Scanned,
    long Migrated,
    long Skipped,
    string Provider,
    TimeSpan Duration);

/// <summary>
/// Type-scoped schema inspection and backfill facade exposed via <c>TEntity.Schema</c>.
/// </summary>
public readonly struct EntitySchemaStatics<TEntity>
    where TEntity : class, IEntity
{
    public async Task<SchemaBackfillResult> Backfill(int batchSize = 500, CancellationToken ct = default)
    {
        if (batchSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(batchSize), "Batch size must be positive.");

        ct.ThrowIfCancellationRequested();

        var sw = Stopwatch.StartNew();
        var shape = EntityShape<TEntity>.Current;
        EntityShape.PublishAliasesFact(shape);

        var transitionOps = shape.Ops as IEntityTransitionOps<TEntity>
            ?? throw new InvalidOperationException($"Entity operations for '{typeof(TEntity).Name}' do not expose bulk schema reads.");
        var provider = transitionOps.ResolveProviderName();

        long scanned = 0;
        long migrated = 0;
        long skipped = 0;
        var dirtyBatch = new List<TEntity>(Math.Min(batchSize, 512));

        using var tracker = EntityShape.EnterLegacyReadTracker();

        await foreach (var entity in transitionOps.BulkRead(batchSize, ct).WithCancellation(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            scanned++;

            bool isDirty;
            if (tracker.IsInstanceMarked(entity))
            {
                isDirty = true;
            }
            else if (tracker.HasUnattributedHit)
            {
                isDirty = await ProbeSingleRowLegacyHit(shape, entity, ct).ConfigureAwait(false);
            }
            else
            {
                isDirty = false;
            }

            if (isDirty)
            {
                dirtyBatch.Add(entity);
                if (dirtyBatch.Count >= batchSize)
                {
                    await shape.Ops.UpsertMany(dirtyBatch, ct).ConfigureAwait(false);
                    migrated += dirtyBatch.Count;
                    dirtyBatch.Clear();
                }
            }
            else
            {
                skipped++;
            }
        }

        if (dirtyBatch.Count > 0)
        {
            await shape.Ops.UpsertMany(dirtyBatch, ct).ConfigureAwait(false);
            migrated += dirtyBatch.Count;
            dirtyBatch.Clear();
        }

        sw.Stop();
        PublishBackfillFact(scanned, migrated, skipped, provider);
        return new SchemaBackfillResult(scanned, migrated, skipped, provider, sw.Elapsed);
    }

    private static async Task<bool> ProbeSingleRowLegacyHit(
        EntityShape<TEntity> shape,
        TEntity entity,
        CancellationToken ct)
    {
        var id = shape.GetIdBoxed(entity);
        if (id is null) return false;

        using var probe = EntityShape.EnterLegacyReadTracker();
        _ = await shape.Ops.GetBoxed(id, ct).ConfigureAwait(false);
        return probe.HasAnyHit;
    }

    private static void PublishBackfillFact(long scanned, long migrated, long skipped, string provider)
    {
        var recorder = AppHost.Current?.GetService(typeof(IKoanRuntimeFactRecorder)) as IKoanRuntimeFactRecorder;
        if (recorder is null) return;

        var entityFullName = typeof(TEntity).FullName ?? typeof(TEntity).Name;
        recorder.Record(new KoanFactDescriptor(
            Infrastructure.Constants.Diagnostics.Codes.SchemaBackfill,
            KoanFactKind.Capability,
            KoanFactState.Healthy,
            $"schema:{entityFullName}",
            $"Schema backfill for {typeof(TEntity).Name} on '{provider}': scanned {scanned}, migrated {migrated}, skipped {skipped}.",
            Infrastructure.Constants.Diagnostics.Reasons.SchemaBackfillCompleted,
            null,
            "Koan.Data.Core.Model",
            entityFullName));
    }
}
