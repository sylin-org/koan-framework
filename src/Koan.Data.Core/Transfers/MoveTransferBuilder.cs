using System.Globalization;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Model;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Transactions;

namespace Koan.Data.Core.Transfers;

public sealed class MoveTransferBuilder<TEntity>
    where TEntity : class, IEntity
{
    private readonly IMoveTransferOps<TEntity> _inner;

    internal MoveTransferBuilder(IMoveTransferOps<TEntity> inner)
        => _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public MoveTransferBuilder<TEntity> From(string? source = null, string? adapter = null, string? partition = null)
    {
        _inner.SetFrom(source, adapter, partition);
        return this;
    }

    public MoveTransferBuilder<TEntity> To(string? source = null, string? adapter = null, string? partition = null)
    {
        _inner.SetTo(source, adapter, partition);
        return this;
    }

    public MoveTransferBuilder<TEntity> FromPartition(string? partition)
    {
        _inner.SetFromPartition(partition);
        return this;
    }

    public MoveTransferBuilder<TEntity> ToPartition(string? partition)
    {
        _inner.SetToPartition(partition);
        return this;
    }

    public MoveTransferBuilder<TEntity> Batch(int size)
    {
        _inner.SetBatch(size);
        return this;
    }

    public MoveTransferBuilder<TEntity> Fidelity(TransferFidelity fidelity)
    {
        _inner.SetFidelity(fidelity);
        return this;
    }

    public MoveTransferBuilder<TEntity> AcrossDatabaseRoutes()
    {
        _inner.SetAcrossDatabaseRoutes();
        return this;
    }

    public MoveTransferBuilder<TEntity> Audit(Action<TransferAuditBatch> callback)
    {
        _inner.AddAudit(callback);
        return this;
    }

    /// <summary>
    /// Fence destination overwrites and source deletions using the entity's <c>[Version]</c> token so newer
    /// destination rows are preserved and concurrently advanced source rows are never deleted.
    /// </summary>
    public MoveTransferBuilder<TEntity> GuardVersions()
    {
        _inner.SetGuardVersions();
        return this;
    }

    /// <summary>
    /// When invoked inside an active transaction or hold, defer the move execution until the transaction commits
    /// instead of throwing; if the transaction rolls back, the move does not execute.
    /// </summary>
    public MoveTransferBuilder<TEntity> DeferOnTransactionCommit()
    {
        _inner.SetDeferOnTransactionCommit();
        return this;
    }

    public Task<TransferResult> Run(CancellationToken ct = default)
        => _inner.RunUntyped(ct);
}

public sealed class MoveTransferBuilder<TEntity, TKey>
    : EntityTransferBuilderBase<TEntity, TKey, MoveTransferBuilder<TEntity, TKey>>, IMoveTransferOps<TEntity>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private bool _guardVersions;
    private bool _deferOnTransactionCommit;

    internal MoveTransferBuilder(Expression<Func<TEntity, bool>>? predicate)
        : base(predicate)
    {
    }

    void IMoveTransferOps<TEntity>.SetGuardVersions() => GuardVersions();
    void IMoveTransferOps<TEntity>.SetDeferOnTransactionCommit() => DeferOnTransactionCommit();

    /// <summary>
    /// Fence destination overwrites and source deletions using the entity's <c>[Version]</c> token so newer
    /// destination rows are preserved and concurrently advanced source rows are never deleted.
    /// </summary>
    public MoveTransferBuilder<TEntity, TKey> GuardVersions()
    {
        _guardVersions = true;
        return this;
    }

    /// <summary>
    /// When invoked inside an active transaction or hold, defer the move execution until the transaction commits
    /// instead of throwing; if the transaction rolls back, the move does not execute.
    /// </summary>
    public MoveTransferBuilder<TEntity, TKey> DeferOnTransactionCommit()
    {
        _deferOnTransactionCommit = true;
        return this;
    }

    private protected override async Task<TransferResult> RunAsTransferResult(CancellationToken ct)
        => await Run(ct).ConfigureAwait(false);

    public Task<TransferResult<TKey>> Run(CancellationToken ct = default)
    {
        if (_deferOnTransactionCommit && EntityContext.CurrentTransaction is { } tx)
        {
            DemandDestination();
            var deferred = SnapshotForDeferred();
            tx.AfterCommitWithContext(token => deferred.Execute(token));
            return Task.FromResult(new TransferResult<TKey> { Kind = TransferKind.Move });
        }

        return Execute(ct);
    }

    private async Task<TransferResult<TKey>> Execute(CancellationToken ct)
    {
        var progress = new TransferProgress();
        await using var operationHorizon = await Admit(TransferKind.Move, writesFrom: true, writesTo: true, progress, ct).ConfigureAwait(false);
        using var fidelity = EnterFidelity();
        var read = 0L;
        var copied = 0L;
        var versionToken = EntityShape.For(typeof(TEntity)).VersionToken;
        await using var confirmed = new TransferJournal<MovedRow>();

        await foreach (var batch in ReadBatches(FromContext, progress, ct).ConfigureAwait(false))
        {
            read = checked(read + batch.Count);
            // Fingerprint and capture versions as read, before write preparation stamps the instances for the destination.
            var moved = new MovedRow[batch.Count];
            for (var i = 0; i < batch.Count; i++)
            {
                var entity = batch[i];
                var (hasVersion, versionText) = CaptureVersion(versionToken, entity);
                moved[i] = new MovedRow(entity.Id, Fingerprint(entity), versionText, hasVersion);
            }

            IReadOnlyList<TEntity> toWrite = batch;
            if (_guardVersions && versionToken is not null)
            {
                var existing = await ReadMany(batch.Select(static e => e.Id).ToArray(), ToContext, ct)
                    .ConfigureAwait(false);
                var filtered = new List<TEntity>(batch.Count);
                for (var i = 0; i < batch.Count; i++)
                {
                    var entity = batch[i];
                    if (existing[i] is { } dest &&
                        CompareVersions(versionToken, versionToken.GetBoxed(dest), versionToken.GetBoxed(entity)) >= 0)
                        continue;
                    filtered.Add(entity);
                }
                toWrite = filtered;
            }

            if (toWrite.Count > 0)
            {
                copied = checked(copied + await WriteBatch(
                    toWrite, TransferDirection.IntoDestination, TransferKind.Move, progress, ct).ConfigureAwait(false));
            }
            foreach (var row in moved)
                await confirmed.Append(row, ct).ConfigureAwait(false);
        }

        var conflicts = new List<TransferConflict<TKey>>();
        var deleted = await DeleteUnchanged(confirmed, versionToken, conflicts, progress, ct).ConfigureAwait(false);
        return Complete(TransferKind.Move, read, copied, deleted, progress, conflicts);
    }

    private MoveTransferBuilder<TEntity, TKey> SnapshotForDeferred()
    {
        var copy = new MoveTransferBuilder<TEntity, TKey>(Predicate);
        copy.CopyBaseSettingsFrom(this);
        copy._guardVersions = _guardVersions;
        return copy;
    }

    /// <summary>
    /// Deletes from the origin only the copied rows that are still there and unchanged since they were read. A row
    /// another writer changed in the meantime stays in the origin and is reported as a conflict, because the
    /// destination holds its older version; a row another writer removed is reported and not counted. On entities with
    /// <c>[Version]</c>, the version token is verified and conditional delete (<c>Version == copiedVersion</c>) is used
    /// where supported so concurrent updates never get silently deleted. A delete that removes fewer rows than asked is
    /// reported and the remaining batches still run (NK-183); one that removes more is an exact-receipt failure.
    /// A moved row is removed physically under the default exact fidelity, even for a soft-delete Entity, because the
    /// destination now holds it; Semantic fidelity removes it as a Remove does, which leaves a tombstone (DATA-0155).
    /// </summary>
    private async Task<long> DeleteUnchanged(
        TransferJournal<MovedRow> journal,
        VersionTokenSpec? versionToken,
        List<TransferConflict<TKey>> conflicts,
        TransferProgress progress,
        CancellationToken ct)
    {
        var deleted = 0L;
        var changed = 0L;
        var absent = 0L;
        var shortfall = 0L;
        var tombstoned = 0L;
        await foreach (var rows in journal.ReadBatches(BatchSize, ct).ConfigureAwait(false))
        {
            using var scope = FromContext?.Apply();
            var current = await Data<TEntity, TKey>.GetMany(rows.Select(row => row.Id).ToArray(), ct)
                .ConfigureAwait(false);
            var unchanged = new List<MovedRow>(rows.Count);
            for (var index = 0; index < rows.Count; index++)
            {
                if (current[index] is not { } entity) absent++;
                else if (VersionMatches(versionToken, entity, rows[index]) &&
                         Fingerprint(entity) == rows[index].Fingerprint)
                    unchanged.Add(rows[index]);
                else
                {
                    changed++;
                    AddConflict(conflicts, rows[index].Id);
                }
            }

            if (unchanged.Count == 0) continue;
            var soft = Data<TEntity, TKey>.TransferRows is { HasDeleteOverride: true } plane ? plane : null;
            if (versionToken is not null && (soft is null || !IsExact) &&
                Data<TEntity, TKey>.As<IConditionalDeleteRepository<TEntity, TKey>>() is { } conditional)
            {
                var fallback = new List<TKey>();
                foreach (var row in unchanged)
                {
                    var expectedVersion = RestoreVersion(versionToken, row);
                    var guard = Filter.Eq(versionToken.PropertyName, expectedVersion);
                    bool removed;
                    try
                    {
                        removed = await conditional.ConditionalDeleteAsync(row.Id, guard, ct).ConfigureAwait(false);
                    }
                    catch (NotSupportedException)
                    {
                        fallback.Add(row.Id);
                        continue;
                    }

                    if (removed)
                    {
                        if (soft is not null && !IsExact) tombstoned++;
                        deleted = checked(deleted + 1);
                    }
                    else
                    {
                        var recheck = await Data<TEntity, TKey>.Get(row.Id, ct).ConfigureAwait(false);
                        if (recheck is not null)
                        {
                            changed++;
                            AddConflict(conflicts, row.Id);
                        }
                        else
                        {
                            shortfall++;
                        }
                    }
                }

                if (fallback.Count > 0)
                {
                    var affected = await DeleteBatchUnconditionally(fallback, soft, ct).ConfigureAwait(false);
                    shortfall += Receipt(fallback.Count, affected);
                    if (soft is not null && !IsExact) tombstoned += affected;
                    deleted = checked(deleted + affected);
                }
            }
            else
            {
                var ids = unchanged.Select(static row => row.Id).ToArray();
                var affected = await DeleteBatchUnconditionally(ids, soft, ct).ConfigureAwait(false);
                shortfall += Receipt(ids.Length, affected);
                if (soft is not null && !IsExact) tombstoned += affected;
                deleted = checked(deleted + affected);
            }
        }

        if (changed != 0)
            progress.Warn($"{changed} moved row(s) changed in the source after they were copied and were kept there, " +
                          "because the destination holds their older version. Conflicts lists " +
                       (changed > conflicts.Count ? $"the first {conflicts.Count}" : "them") +
                          "; run the Move again to carry the newer versions.");
        if (absent != 0)
            progress.Warn($"{absent} moved row(s) were no longer in the source when the Move removed its copies; " +
                          "another writer removed them, and they are not counted as deleted.");
        if (shortfall != 0)
            progress.Warn($"{shortfall} moved row(s) were copied but not removed from the source by this Move: another " +
                          "writer removed them between the check and the delete, or the store removed fewer than asked. " +
                          "They are in the destination; run the Move again to remove any still in the source.");
        if (tombstoned != 0)
            progress.Warn($"{tombstoned} moved row(s) remain in the source as soft-delete tombstones, because Semantic " +
                          "fidelity removes each row as a Remove does. The default exact fidelity removes them physically.");
        return deleted;
    }

    private void AddConflict(List<TransferConflict<TKey>> conflicts, TKey id)
    {
        if (conflicts.Count < BatchSize)
            conflicts.Add(new TransferConflict<TKey>(id,
                "The source row changed after it was copied; it was kept in the source."));
    }

    private async Task<int> DeleteBatchUnconditionally(
        IReadOnlyList<TKey> ids,
        ITransferRows<TEntity, TKey>? soft,
        CancellationToken ct)
        => soft is not null && IsExact
            ? await soft.Purge(ids, ct).ConfigureAwait(false)
            : await Data<TEntity, TKey>.DeleteMany(ids, ct).ConfigureAwait(false);

    private static (bool HasVersion, string? VersionText) CaptureVersion(VersionTokenSpec? token, TEntity entity)
    {
        if (token is null) return (false, null);
        var value = token.GetBoxed(entity);
        if (value is null) return (false, null);
        if (token.PropertyType == typeof(long))
            return (true, ((long)value).ToString(CultureInfo.InvariantCulture));
        if (token.PropertyType == typeof(int))
            return (true, ((int)value).ToString(CultureInfo.InvariantCulture));
        return (true, (string)value);
    }

    private static object? RestoreVersion(VersionTokenSpec token, MovedRow row)
    {
        if (!row.HasVersion || row.Version is null) return null;
        if (token.PropertyType == typeof(long))
            return long.Parse(row.Version, CultureInfo.InvariantCulture);
        if (token.PropertyType == typeof(int))
            return int.Parse(row.Version, CultureInfo.InvariantCulture);
        return row.Version;
    }

    private static bool VersionMatches(VersionTokenSpec? token, TEntity entity, MovedRow row)
        => token is null || Equals(token.GetBoxed(entity), RestoreVersion(token, row));

    private static int CompareVersions(VersionTokenSpec token, object? destinationVersion, object? sourceVersion)
    {
        if (token.PropertyType == typeof(long))
        {
            var dest = destinationVersion is long dl ? dl : 0L;
            var src = sourceVersion is long sl ? sl : 0L;
            return dest.CompareTo(src);
        }
        if (token.PropertyType == typeof(int))
        {
            var dest = destinationVersion is int di ? di : 0;
            var src = sourceVersion is int si ? si : 0;
            return dest.CompareTo(src);
        }
        return string.Compare(destinationVersion as string, sourceVersion as string, StringComparison.Ordinal);
    }

    private static string Fingerprint(TEntity entity)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            EntityJsonSerialization.SerializeDocument(entity))));

    private sealed record MovedRow(TKey Id, string Fingerprint, string? Version = null, bool HasVersion = false);
}
