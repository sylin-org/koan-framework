using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sources;

namespace Koan.Data.Relational.Execution;

public abstract partial class RelationalRepositoryBase<TEntity, TKey>
{
    public IBatchSet<TEntity, TKey> CreateBatch() => new RelationalBatch(this);

    private sealed class RelationalBatch(RelationalRepositoryBase<TEntity, TKey> repository) :
        IBatchSet<TEntity, TKey>,
        IConditionalBatchDelete<TEntity, TKey>
    {
        private readonly List<Queued> _operations = [];

        public BatchExecutionCapabilities ExecutionCapabilities =>
            BatchExecutionCapabilities.Atomic | BatchExecutionCapabilities.CompleteItemOutcomes;

        public IBatchSet<TEntity, TKey> Add(TEntity entity)
        {
            ArgumentNullException.ThrowIfNull(entity);
            _operations.Add(new Queued(BatchOperation.Add, entity, default, null));
            return this;
        }

        public IBatchSet<TEntity, TKey> Update(TEntity entity)
        {
            ArgumentNullException.ThrowIfNull(entity);
            _operations.Add(new Queued(BatchOperation.Update, entity, default, null));
            return this;
        }

        public IBatchSet<TEntity, TKey> Update(TKey id, Action<TEntity> mutate)
        {
            ArgumentNullException.ThrowIfNull(mutate);
            _operations.Add(new Queued(BatchOperation.Mutate, null, id, mutate));
            return this;
        }

        public IBatchSet<TEntity, TKey> Delete(TKey id)
        {
            _operations.Add(new Queued(BatchOperation.Delete, null, id, null));
            return this;
        }

        public IBatchSet<TEntity, TKey> DeleteIf(TKey id, Filter guard)
        {
            ArgumentNullException.ThrowIfNull(guard);
            _operations.Add(new Queued(BatchOperation.Delete, null, id, null, guard));
            return this;
        }

        public IBatchSet<TEntity, TKey> Clear()
        {
            _operations.Clear();
            return this;
        }

        public async Task<BatchResult> Save(BatchOptions? options = null, CancellationToken ct = default)
        {
            if (options?.MaxItems is { } maximum && _operations.Count > maximum)
                throw new InvalidOperationException(
                    $"The queued {repository.ProviderName} batch has {_operations.Count} items, exceeding its declared bound of {maximum}.");

            var plan = await repository.BoundPlan(ct).ConfigureAwait(false);
            await repository.Ready(plan, ct).ConfigureAwait(false);
            repository.SourcePlan.Demand(DataOperationEffect.Write, "batch");
            // Trap 8 (DATA-0183): every queued save is routed before the transaction opens, so a refusal leaves no row written.
            if (plan.Columns is not null)
                foreach (var queued in _operations)
                    if (queued.Entity is { } entity)
                        _ = repository.RouteOf(plan, entity);

            await using var session = await repository.OpenSession(ct).ConfigureAwait(false);
            await using var tx = await repository.BeginOperationTransaction(session, immediate: false, ct)
                .ConfigureAwait(false);
            var work = session.WithTransaction(tx.Transaction);

            var outcomes = new List<BatchItemResult>(_operations.Count);
            var added = 0;
            var updated = 0;
            var deleted = 0;

            for (var index = 0; index < _operations.Count; index++)
            {
                var operation = _operations[index];
                switch (operation.Kind)
                {
                    case BatchOperation.Add:
                        await repository.SaveOne(work, plan, operation.Entity!, ct).ConfigureAwait(false);
                        added++;
                        outcomes.Add(new BatchItemResult(index, operation.Kind, BatchItemOutcome.Applied));
                        break;
                    case BatchOperation.Update:
                        await repository.SaveOne(work, plan, operation.Entity!, ct).ConfigureAwait(false);
                        updated++;
                        outcomes.Add(new BatchItemResult(index, operation.Kind, BatchItemOutcome.Applied));
                        break;
                    case BatchOperation.Mutate:
                    {
                        var current = await repository.GetCore(work, plan, operation.Id!, ct).ConfigureAwait(false);
                        if (current is null)
                        {
                            outcomes.Add(new BatchItemResult(index, operation.Kind, BatchItemOutcome.Missing));
                            break;
                        }
                        operation.Mutate!(current);
                        await repository.SaveOne(work, plan, current, ct).ConfigureAwait(false);
                        updated++;
                        outcomes.Add(new BatchItemResult(index, operation.Kind, BatchItemOutcome.Applied));
                        break;
                    }
                    case BatchOperation.Delete:
                    {
                        var count = await repository.DeleteCore(
                            work,
                            plan,
                            [operation.Id!],
                            operation.Guard,
                            ct).ConfigureAwait(false);
                        deleted += count;
                        outcomes.Add(new BatchItemResult(
                            index,
                            operation.Kind,
                            count == 0 ? BatchItemOutcome.Missing : BatchItemOutcome.Applied));
                        break;
                    }
                    default:
                        throw new ArgumentOutOfRangeException();
                }
            }

            await tx.Commit(ct).ConfigureAwait(false);
            return new BatchResult(added, updated, deleted)
            {
                Atomicity = BatchAtomicity.Atomic,
                Items = outcomes,
                HasCompleteItemOutcomes = true
            };
        }

        private sealed record Queued(
            BatchOperation Kind,
            TEntity? Entity,
            TKey? Id,
            Action<TEntity>? Mutate,
            Filter? Guard = null);
    }
}
