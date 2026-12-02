using System.Linq.Expressions;
using Koan.Data.Abstractions;

namespace Koan.Data.Core.Transfers;

public sealed class CopyTransferBuilder<TEntity>
    where TEntity : class, IEntity
{
    private readonly ITransferOps<TEntity> _inner;

    internal CopyTransferBuilder(ITransferOps<TEntity> inner)
        => _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public CopyTransferBuilder<TEntity> From(string? source = null, string? adapter = null, string? partition = null)
    {
        _inner.SetFrom(source, adapter, partition);
        return this;
    }

    public CopyTransferBuilder<TEntity> To(string? source = null, string? adapter = null, string? partition = null)
    {
        _inner.SetTo(source, adapter, partition);
        return this;
    }

    public CopyTransferBuilder<TEntity> FromPartition(string? partition)
    {
        _inner.SetFromPartition(partition);
        return this;
    }

    public CopyTransferBuilder<TEntity> ToPartition(string? partition)
    {
        _inner.SetToPartition(partition);
        return this;
    }

    public CopyTransferBuilder<TEntity> Batch(int size)
    {
        _inner.SetBatch(size);
        return this;
    }

    public CopyTransferBuilder<TEntity> Fidelity(TransferFidelity fidelity)
    {
        _inner.SetFidelity(fidelity);
        return this;
    }

    public CopyTransferBuilder<TEntity> AcrossDatabaseRoutes()
    {
        _inner.SetAcrossDatabaseRoutes();
        return this;
    }

    public CopyTransferBuilder<TEntity> Audit(Action<TransferAuditBatch> callback)
    {
        _inner.AddAudit(callback);
        return this;
    }

    public Task<TransferResult> Run(CancellationToken ct = default)
        => _inner.RunUntyped(ct);
}

public sealed class CopyTransferBuilder<TEntity, TKey>
    : EntityTransferBuilderBase<TEntity, TKey, CopyTransferBuilder<TEntity, TKey>>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    internal CopyTransferBuilder(Expression<Func<TEntity, bool>>? predicate)
        : base(predicate)
    {
    }

    private protected override async Task<TransferResult> RunAsTransferResult(CancellationToken ct)
        => await Run(ct).ConfigureAwait(false);

    public async Task<TransferResult<TKey>> Run(CancellationToken ct = default)
    {
        var progress = new TransferProgress();
        await using var operationHorizon = await Admit(TransferKind.Copy, writesFrom: false, writesTo: true, progress, ct).ConfigureAwait(false);
        using var fidelity = EnterFidelity();
        if (operationHorizon is null) return Complete(TransferKind.Copy, 0, 0, 0, progress);
        var read = 0L;
        var copied = 0L;

        await foreach (var batch in ReadBatches(FromContext, progress, ct).ConfigureAwait(false))
        {
            read = checked(read + batch.Count);
            copied = checked(copied + await WriteBatch(
                batch, TransferDirection.IntoDestination, TransferKind.Copy, progress, ct).ConfigureAwait(false));
        }

        return Complete(TransferKind.Copy, read, copied, 0, progress);
    }
}
