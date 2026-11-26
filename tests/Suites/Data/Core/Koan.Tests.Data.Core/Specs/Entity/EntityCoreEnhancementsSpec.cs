using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Decorators;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Relationships;
using Koan.Data.Core.Transactions;
using Koan.Tests.Data.Core.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Entities;

[Collection(nameof(EntityCoreEnhancementsSpec))]
[CollectionDefinition(nameof(EntityCoreEnhancementsSpec), DisableParallelization = true)]
public sealed class EntityCoreEnhancementsSpec
{
    [Fact]
    public async Task Batched_LoadParents_and_LoadChildren_execute_single_In_query_across_ten_items()
    {
        var spy = new QuerySpyDecorator();
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(
            includeSqlite: true,
            configureServices: services => services.AddSingleton<IDataRepositoryDecorator>(spy));
        using var partition = runtime.UsePartition();

        var parents = new List<BatchParent>(10);
        var children = new List<BatchChild>(10);
        for (var i = 0; i < 10; i++)
        {
            var parent = new BatchParent { Name = $"Parent-{i}" };
            await parent.Save();
            parents.Add(parent);

            var child = new BatchChild { ParentId = parent.Id, Title = $"Child-{i}" };
            await child.Save();
            children.Add(child);
        }

        spy.Reset();
        var loadedParents = await children.LoadParents<BatchChild, BatchParent>();
        loadedParents.Should().HaveCount(10);
        for (var i = 0; i < 10; i++)
        {
            loadedParents[children[i]].Should().NotBeNull();
            loadedParents[children[i]]!.Name.Should().Be($"Parent-{i}");
        }

        spy.GetCount<BatchParent>().Should().Be(0, "LoadParents must batch instead of issuing N Get calls");
        spy.GetManyCount<BatchParent>().Should().Be(0);
        var parentQueries = spy.QueriesFor<BatchParent>();
        parentQueries.Should().ContainSingle("LoadParents must execute a single In(...) query");
        ContainsInFilter(parentQueries[0].Filter, nameof(BatchParent.Id)).Should().BeTrue();

        spy.Reset();
        var loadedChildren = await parents.LoadChildren<BatchParent, BatchChild>();
        loadedChildren.Should().HaveCount(10);
        for (var i = 0; i < 10; i++)
        {
            loadedChildren[parents[i]].Should().ContainSingle()
                .Which.Title.Should().Be($"Child-{i}");
        }

        spy.GetCount<BatchChild>().Should().Be(0);
        spy.GetManyCount<BatchChild>().Should().Be(0);
        var childQueries = spy.QueriesFor<BatchChild>();
        childQueries.Should().ContainSingle("LoadChildren must execute a single In(...) query per edge");
        ContainsInFilter(childQueries[0].Filter, nameof(BatchChild.ParentId)).Should().BeTrue();
    }

    [Fact]
    public async Task Validation_annotations_and_IValidatedEntity_reject_invalid_Save_and_Batch_with_Refusal()
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync();
        using var partition = runtime.UsePartition();

        var missingName = () => new ValidatedItem { Name = "", Code = "OK", Quantity = 5, Sku = "SKU-1" }.Save();
        var requiredRefusal = (await missingName.Should().ThrowAsync<Refusal>()).Which;
        requiredRefusal.Reason.Kind.Should().Be(ReasonKind.Invalid);
        requiredRefusal.Reason.Field.Should().Be("name");

        var tooLongCode = () => new ValidatedItem { Name = "Valid", Code = "12345678901", Quantity = 5, Sku = "SKU-1" }.Save();
        var maxLengthRefusal = (await tooLongCode.Should().ThrowAsync<Refusal>()).Which;
        maxLengthRefusal.Reason.Kind.Should().Be(ReasonKind.Invalid);
        maxLengthRefusal.Reason.Field.Should().Be("code");

        var outOfRange = () => new ValidatedItem { Name = "Valid", Code = "OK", Quantity = 101, Sku = "SKU-1" }.Save();
        var rangeRefusal = (await outOfRange.Should().ThrowAsync<Refusal>()).Which;
        rangeRefusal.Reason.Kind.Should().Be(ReasonKind.Invalid);
        rangeRefusal.Reason.Field.Should().Be("quantity");

        var domainInvalid = () => new ValidatedItem { Name = "Widget", Code = "OK", Quantity = 5, Sku = "Widget" }.Save();
        var validatedRefusal = (await domainInvalid.Should().ThrowAsync<Refusal>()).Which;
        validatedRefusal.Reason.Kind.Should().Be(ReasonKind.Invalid);
        validatedRefusal.Reason.Field.Should().Be("sku");

        var batchInvalid = () => ValidatedItem.Batch()
            .Add(new ValidatedItem { Name = "Valid", Code = "OK", Quantity = 0, Sku = "SKU-2" })
            .Save();
        var batchRefusal = (await batchInvalid.Should().ThrowAsync<Refusal>()).Which;
        batchRefusal.Reason.Kind.Should().Be(ReasonKind.Invalid);
        batchRefusal.Reason.Field.Should().Be("quantity");
        (await ValidatedItem.All()).Should().BeEmpty("rejected writes must not persist");

        var valid = await new ValidatedItem { Name = "Widget", Code = "OK", Quantity = 50, Sku = "SKU-1" }.Save();
        (await ValidatedItem.Get(valid.Id)).Should().NotBeNull();

        var batched = new ValidatedItem { Name = "Sprocket", Code = "SP", Quantity = 10, Sku = "SKU-3" };
        var batchResult = await ValidatedItem.Batch().Add(batched).Save();
        batchResult.Added.Should().Be(1);
        (await ValidatedItem.Get(batched.Id)).Should().NotBeNull();
    }

    [Fact]
    public async Task Version_attribute_auto_increments_and_rejects_stale_concurrent_Save()
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(includeSqlite: true);
        using var partition = runtime.UsePartition();

        var doc = new VersionedDocument { Title = "v1" };
        doc.Version.Should().Be(0);

        await doc.Save();
        doc.Version.Should().Be(1);

        doc.Title = "v2";
        await doc.Save();
        doc.Version.Should().Be(2);

        doc.Title = "v3";
        await doc.Save();
        doc.Version.Should().Be(3);

        var stale = new VersionedDocument { Id = doc.Id, Version = 2, Title = "stale-overwrite" };
        var act = () => stale.Save();
        var conflict = (await act.Should().ThrowAsync<Refusal>()).Which;
        conflict.Reason.Kind.Should().Be(ReasonKind.Conflict);
        conflict.Reason.Word.Should().Be("concurrency");
        stale.Version.Should().Be(2, "failed optimistic concurrency save must restore the caller's expected version");

        var stored = await VersionedDocument.Get(doc.Id);
        stored.Should().NotBeNull();
        stored!.Version.Should().Be(3);
        stored.Title.Should().Be("v3");
    }

    [Fact]
    public async Task StreamChanges_emits_immediately_outside_transactions_defers_until_AtomicCommit_and_drops_on_rollback()
    {
        var sink = new RecordingChangeSink();
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(
            includeSqlite: true,
            configureServices: services => services.AddSingleton<IEntityChangeSink>(sink));
        using var partition = runtime.UsePartition();

        // 1. Outside transactions -> immediate emission on Save and Remove
        var direct = new StreamedNote { Text = "direct" };
        await direct.Save();
        sink.Changes.Should().ContainSingle(c =>
            c.EntityType == typeof(StreamedNote)
            && c.Kind == EntityChangeKind.Upserted
            && Equals(c.Key, direct.Id));

        await direct.Remove();
        sink.Changes.Should().HaveCount(2);
        sink.Changes[1].Kind.Should().Be(EntityChangeKind.Deleted);
        sink.Changes[1].Key.Should().Be(direct.Id);

        // 2. Inside Atomic transaction -> deferred until Commit
        sink.Clear();
        var first = new StreamedNote { Text = "tx-1" };
        var second = new StreamedNote { Text = "tx-2" };
        using (EntityContext.Transaction("stream-atomic-commit", TransactionGuarantee.Atomic))
        {
            await first.Save();
            await second.Save();
            sink.Changes.Should().BeEmpty("uncommitted writes must not stream before Commit");
            await EntityContext.Commit();
        }

        sink.Changes.Select(c => (c.Kind, (string)c.Key)).Should().Equal(
            (EntityChangeKind.Upserted, first.Id),
            (EntityChangeKind.Upserted, second.Id));

        // 3. Inside Atomic transaction -> nothing emitted on Rollback
        sink.Clear();
        var rolledBack = new StreamedNote { Text = "tx-rollback" };
        using (EntityContext.Transaction("stream-atomic-rollback", TransactionGuarantee.Atomic))
        {
            await rolledBack.Save();
            await EntityContext.Rollback();
        }

        sink.Changes.Should().BeEmpty("rolled-back writes must never stream");
        (await StreamedNote.Get(rolledBack.Id)).Should().BeNull();
    }

    private static bool ContainsInFilter(Filter? filter, string fieldName)
    {
        if (filter is null) return false;
        return filter switch
        {
            FieldFilter ff => ff.Operator == FilterOperator.In && string.Equals(ff.Field.Leaf, fieldName, StringComparison.Ordinal),
            AllOf all => all.Operands.Any(op => ContainsInFilter(op, fieldName)),
            AnyOf any => any.Operands.Any(op => ContainsInFilter(op, fieldName)),
            _ => false
        };
    }

    [DataAdapter("sqlite")]
    private sealed class BatchParent : Entity
    {
        public string Name { get; set; } = "";
    }

    [DataAdapter("sqlite")]
    private sealed class BatchChild : Entity
    {
        [Parent(typeof(BatchParent))]
        public string ParentId { get; set; } = "";

        public string Title { get; set; } = "";
    }

    [DataAdapter("inmemory")]
    private sealed class ValidatedItem : Entity, IValidatedEntity
    {
        [Required]
        public string Name { get; set; } = "";

        [MaxLength(10)]
        public string Code { get; set; } = "";

        [Range(1, 100)]
        public int Quantity { get; set; } = 1;

        public string Sku { get; set; } = "";

        public void Validate()
        {
            if (string.Equals(Sku, Name, StringComparison.OrdinalIgnoreCase))
                throw new Refusal(Reason.Invalid("sku", "SKU cannot match Name."));
        }
    }

    [DataAdapter("sqlite")]
    private sealed class VersionedDocument : Entity
    {
        public string Title { get; set; } = "";

        [Version]
        public long Version { get; set; }
    }

    [StreamChanges]
    [DataAdapter("sqlite")]
    private sealed class StreamedNote : Entity
    {
        public string Text { get; set; } = "";
    }

    private sealed class RecordingChangeSink : IEntityChangeSink
    {
        private readonly List<EntityChange> _changes = new();

        public IReadOnlyList<EntityChange> Changes
        {
            get { lock (_changes) return _changes.ToArray(); }
        }

        public void Clear()
        {
            lock (_changes) _changes.Clear();
        }

        public ValueTask OnChanged(EntityChange change, CancellationToken ct = default)
        {
            lock (_changes) _changes.Add(change);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class QuerySpyDecorator : IDataRepositoryDecorator
    {
        private readonly ConcurrentDictionary<Type, List<QueryDefinition>> _queries = new();
        private readonly ConcurrentDictionary<Type, int> _gets = new();
        private readonly ConcurrentDictionary<Type, int> _getManys = new();

        public void Reset()
        {
            _queries.Clear();
            _gets.Clear();
            _getManys.Clear();
        }

        public IReadOnlyList<QueryDefinition> QueriesFor<TEntity>()
            => _queries.TryGetValue(typeof(TEntity), out var list) ? list.ToArray() : [];

        public int GetCount<TEntity>() => _gets.GetValueOrDefault(typeof(TEntity));
        public int GetManyCount<TEntity>() => _getManys.GetValueOrDefault(typeof(TEntity));

        public object? TryDecorate(Type entityType, Type keyType, object repository, IServiceProvider services)
        {
            if (entityType != typeof(BatchParent) && entityType != typeof(BatchChild))
                return null;

            var wrapperType = typeof(SpyRepository<,>).MakeGenericType(entityType, keyType);
            return Activator.CreateInstance(wrapperType, repository, this);
        }

        internal void RecordQuery(Type entityType, QueryDefinition query)
            => _queries.GetOrAdd(entityType, static _ => new List<QueryDefinition>()).Add(query);

        internal void RecordGet(Type entityType)
            => _gets.AddOrUpdate(entityType, 1, static (_, count) => count + 1);

        internal void RecordGetMany(Type entityType)
            => _getManys.AddOrUpdate(entityType, 1, static (_, count) => count + 1);

        private sealed class SpyRepository<TEntity, TKey>(
            IDataRepository<TEntity, TKey> inner,
            QuerySpyDecorator owner) :
            IDataRepository<TEntity, TKey>,
            IQueryRepository<TEntity, TKey>,
            IDescribesCapabilities,
            IInstructionExecutor<TEntity>
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
        {
            public Task EnsureReady(CancellationToken ct = default) => inner.EnsureReady(ct);

            public Task<TEntity?> Get(TKey id, CancellationToken ct = default)
            {
                owner.RecordGet(typeof(TEntity));
                return inner.Get(id, ct);
            }

            public Task<IReadOnlyList<TEntity?>> GetMany(IEnumerable<TKey> ids, CancellationToken ct = default)
            {
                owner.RecordGetMany(typeof(TEntity));
                return inner.GetMany(ids, ct);
            }

            public Task<TEntity> Upsert(TEntity model, CancellationToken ct = default) => inner.Upsert(model, ct);
            public Task<bool> Delete(TKey id, CancellationToken ct = default) => inner.Delete(id, ct);
            public Task<int> UpsertMany(IEnumerable<TEntity> models, CancellationToken ct = default) => inner.UpsertMany(models, ct);
            public Task<int> DeleteMany(IEnumerable<TKey> ids, CancellationToken ct = default) => inner.DeleteMany(ids, ct);
            public Task<int> DeleteAll(CancellationToken ct = default) => inner.DeleteAll(ct);
            public Task<long> RemoveAll(RemoveStrategy strategy, CancellationToken ct = default) => inner.RemoveAll(strategy, ct);
            public IBatchSet<TEntity, TKey> CreateBatch() => inner.CreateBatch();

            public Task<RepositoryQueryResult<TEntity>> Query(QueryDefinition query, CancellationToken ct = default)
            {
                owner.RecordQuery(typeof(TEntity), query);
                return ((IQueryRepository<TEntity, TKey>)inner).Query(query, ct);
            }

            public Task<CountResult> Count(QueryDefinition query, CancellationToken ct = default)
                => ((IQueryRepository<TEntity, TKey>)inner).Count(query, ct);

            public void Describe(ICapabilities caps)
                => DataCaps.Describe(inner, inner.GetType().Name).CopyInto(caps);

            public Task<TResult> ExecuteAsync<TResult>(Instruction instruction, CancellationToken ct = default)
                => ((IInstructionExecutor<TEntity>)inner).ExecuteAsync<TResult>(instruction, ct);
        }
    }
}
