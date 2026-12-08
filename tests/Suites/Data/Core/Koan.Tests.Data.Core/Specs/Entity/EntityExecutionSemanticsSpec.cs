using AwesomeAssertions;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Model;
using Koan.Data.Core.Execution;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Stores;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Tests.Data.Core.Support;
using System.Linq.Expressions;

namespace Koan.Tests.Data.Core.Specs.Entities;

public sealed class EntityExecutionSemanticsSpec
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Insert_transforms_detached_values_but_cannot_retarget_identity(bool changeIdentity)
    {
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        var repository = new ReceiptStore(advertiseInsert: true)
        {
            InsertResult = payload =>
            {
                payload.Value.Should().Be("ENCODED");
                return true;
            }
        };
        var model = new ReceiptEntity { Id = "one", Value = "plain" };
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository),
            fieldTransforms: new StorageFieldTransformPlan([new InsertTransform(changeIdentity)]));
        if (changeIdentity)
        {
            await ((Func<Task>)(() => facade.Insert(model))).Should().ThrowAsync<InvalidOperationException>();
            repository.InsertCalls.Should().Be(0);
        }
        else
        {
            var result = await facade.Insert(model);
            result.Entity.Should().BeSameAs(model);
            result.Entity!.Value.Should().Be("plain");
        }
        model.Id.Should().Be("one");
        model.Value.Should().Be("plain");
    }

    private sealed class InsertTransform(bool changeIdentity) : IFieldTransformContributor, IFieldTransform
    {
        public string Id => "insert-test-transform";
        public IFieldTransform? Build(Type entityType) => entityType == typeof(ReceiptEntity) ? this : null;
        public void ApplyOnWrite(object entity)
        {
            var model = (ReceiptEntity)entity;
            model.Value = "ENCODED";
            if (changeIdentity) model.Id = "other";
        }
        public void ApplyOnRead(object entity) { }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Insert_preserves_lifecycle_without_reading_a_hidden_prior(bool conflict)
    {
        var before = 0;
        var after = 0;
        var lifecycle = new EntityLifecyclePlan<ReceiptEntity>();
        lifecycle.AddBeforeUpsert(context =>
        {
            context.Prior.Should().BeNull();
            before++;
            return ValueTask.FromResult(context.Proceed());
        });
        lifecycle.AddAfterUpsert(_ => { after++; return ValueTask.CompletedTask; });
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        var repository = new ReceiptStore(advertiseInsert: true)
        {
            InsertResult = _ => !conflict
        };
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository), lifecycle: lifecycle);
        var result = await facade.Insert(new ReceiptEntity { Id = "one" });
        result.Outcome.Should().Be(conflict ? MutationOutcome.Conflict : MutationOutcome.Inserted);
        before.Should().Be(1);
        after.Should().Be(conflict ? 0 : 1);
        repository.ReadCalls.Should().Be(0);
        repository.WriteCalls.Should().Be(0);
        repository.InsertCalls.Should().Be(1);
    }

    [Fact]
    public async Task Unsupported_insert_rejects_before_lifecycle_or_dispatch()
    {
        var lifecycle = new EntityLifecyclePlan<ReceiptEntity>();
        lifecycle.AddBeforeUpsert(_ => throw new Exception("Lifecycle must not run"));
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        var repository = new ReceiptStore();
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository), lifecycle: lifecycle);
        await ((Func<Task>)(() => facade.Insert(new ReceiptEntity()))).Should().ThrowAsync<NotSupportedException>();
        repository.InsertCalls.Should().Be(0);
        repository.ReadCalls.Should().Be(0);
    }

    [Theory]
    [InlineData("wrong-key")]
    [InlineData("updated")]
    [InlineData("unknown")]
    [InlineData("conflict-entity")]
    public async Task Impossible_insert_receipts_never_complete_or_replay(string defect)
    {
        var after = 0;
        var lifecycle = new EntityLifecyclePlan<ReceiptEntity>();
        lifecycle.AddAfterUpsert(_ => { after++; return ValueTask.CompletedTask; });
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        // A store's insert answers only true or false, so the receipt is forged where one can be: a path decorator.
        var repository = new ReceiptStore(advertiseInsert: true) { InsertResult = _ => true };
        var path = new LyingPath(host.Path(repository))
        {
            InsertReceipt = receipt => defect switch
            {
                "wrong-key" => new("other", MutationOutcome.Inserted, receipt.Entity, DataCommitOutcome.Committed),
                "updated" => new(receipt.Key, MutationOutcome.Updated, receipt.Entity, DataCommitOutcome.Committed),
                "unknown" => new(receipt.Key, MutationOutcome.Inserted, receipt.Entity, DataCommitOutcome.Unknown),
                _ => new(receipt.Key, MutationOutcome.Conflict, receipt.Entity, DataCommitOutcome.NotCommitted)
            }
        };
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(path, lifecycle: lifecycle);
        var error = await ((Func<Task>)(() => facade.Insert(new ReceiptEntity { Id = "one" })))
            .Should().ThrowAsync<MutationReceiptRejectedException>();
        error.Which.CommitOutcome.Should().Be(DataCommitOutcome.Unknown);
        after.Should().Be(0);
        repository.InsertCalls.Should().Be(1);
        repository.WriteCalls.Should().Be(0);
    }

    [Fact]
    public async Task Get_many_normalizes_order_duplicates_and_missing_slots()
    {
        var one = new ReceiptEntity { Id = "one", Value = "1" };
        var two = new ReceiptEntity { Id = "two", Value = "2" };
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        // One slot per requested key, as a bulk read must return, but out of order and without the duplicate.
        var repository = new ReceiptStore
        {
            ReadManyResult = [two, one, null, null]
        };
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository));

        var result = await facade.GetMany(["one", "missing", "two", "one"]);

        result.Should().HaveCount(4);
        result[0].Should().BeSameAs(one);
        result[1].Should().BeNull();
        result[2].Should().BeSameAs(two);
        result[3].Should().BeSameAs(one);
    }

    [Fact]
    public async Task Get_many_rejects_an_unrequested_identity()
    {
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        var repository = new ReceiptStore
        {
            ReadManyResult = [new ReceiptEntity { Id = "other" }]
        };
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository));

        var read = () => facade.GetMany(["requested"]);

        await read.Should().ThrowAsync<GetManyReceiptRejectedException>();
    }

    [Fact]
    public async Task Get_many_rejects_a_bulk_read_that_returns_fewer_slots_than_keys()
    {
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        // A bulk read answers one slot per key; two slots for four keys cannot be placed and is refused, not guessed.
        var repository = new ReceiptStore
        {
            ReadManyResult = [new ReceiptEntity { Id = "two" }, new ReceiptEntity { Id = "one" }]
        };
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository));

        var read = () => facade.GetMany(["one", "missing", "two", "one"]);

        await read.Should().ThrowAsync<GetManyReceiptRejectedException>();
    }

    [Fact]
    public async Task Atomic_batch_rejects_before_deferred_load_or_native_save_without_exact_seam()
    {
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        // A store declares and executes an atomic batch through one interface; this one has none.
        var repository = new ReceiptStore();
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository));
        var batch = facade.CreateBatch().Update("missing", entity => entity.Value = "changed");

        var save = () => batch.Save(new BatchOptions(RequireAtomic: true));

        await save.Should().ThrowAsync<NotSupportedException>();
        repository.ReadCalls.Should().Be(0);
        repository.Batch.SaveCalls.Should().Be(0);
        repository.WriteCalls.Should().Be(0);
        repository.WriteManyCalls.Should().Be(0);
    }

    [Fact]
    public async Task Deferred_mutation_missing_target_fails_before_native_save()
    {
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        var repository = new ReceiptStore();
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository));

        var save = () => facade.CreateBatch()
            .Update("missing", entity => entity.Value = "changed")
            .Save();

        var failure = (await save.Should().ThrowAsync<BatchMutationTargetNotFoundException>()).Which;
        failure.OperationIndex.Should().Be(0);
        repository.WriteCalls.Should().Be(0);
        repository.WriteManyCalls.Should().Be(0);
    }

    [Fact]
    public async Task Atomic_batch_requires_and_returns_the_native_atomic_receipt()
    {
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        var repository = new ReceiptStore(advertiseAtomic: true);
        repository.Batch.ResultAtomicity = BatchAtomicity.Atomic;
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository));

        var result = await facade.CreateBatch()
            .Add(new ReceiptEntity { Id = "one" })
            .Save(new BatchOptions(RequireAtomic: true));

        result.Atomicity.Should().Be(BatchAtomicity.Atomic);
        repository.Batch.SaveCalls.Should().Be(1);
    }

    [Fact]
    public async Task Batch_facade_exposes_only_the_execution_capabilities_the_store_declares()
    {
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        var qualified = new ReceiptStore(advertiseAtomic: true);
        qualified.Batch.Outcomes = true;

        var qualifiedBatch = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(qualified)).CreateBatch();

        qualifiedBatch.IsAtomic.Should().BeTrue();
        qualifiedBatch.ReportsItemOutcomes.Should().BeTrue();

        var unadvertised = new ReceiptStore();
        unadvertised.Batch.Outcomes = true;

        var conservativeBatch = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(unadvertised)).CreateBatch();

        conservativeBatch.IsAtomic.Should().BeFalse(
            "atomicity is public only when the store implements the atomic batch primitive");
        conservativeBatch.ReportsItemOutcomes.Should().BeFalse(
            "item outcomes come only from the atomic batch primitive; the composed batch reports counts");
    }

    [Fact]
    public async Task False_atomic_receipt_rejects_after_one_dispatch_without_replay()
    {
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        var repository = new ReceiptStore(advertiseAtomic: true);
        repository.Batch.ResultAtomicity = BatchAtomicity.NotGuaranteed;
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository));

        var save = () => facade.CreateBatch()
            .Add(new ReceiptEntity { Id = "one" })
            .Save(new BatchOptions(RequireAtomic: true));

        var failure = (await save.Should().ThrowAsync<BatchReceiptRejectedException>()).Which;
        failure.CommitOutcome.Should().Be(Koan.Data.Abstractions.Failures.DataCommitOutcome.Unknown);
        repository.Batch.SaveCalls.Should().Be(1);
    }

    [Fact]
    public async Task Batch_applies_the_same_timestamp_plan_as_single_upsert()
    {
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        var repository = new ReceiptStore();
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository));
        var entity = new ReceiptEntity { Value = "new" };

        await facade.CreateBatch().Add(entity).Save();

        entity.Id.Should().NotBeNullOrWhiteSpace();
        entity.CreatedAt.Should().NotBe(default);
        entity.UpdatedAt.Should().NotBe(default);
        repository.Written.Should().ContainSingle().Which.Should().BeSameAs(entity);
    }

    [Fact]
    public async Task Lifecycle_bulk_upsert_prepares_all_then_uses_one_native_bulk_dispatch()
    {
        var before = 0;
        var after = 0;
        var lifecycle = new EntityLifecyclePlan<ReceiptEntity>();
        lifecycle.AddBeforeUpsert(context =>
        {
            before++;
            context.Current.Value += "-prepared";
            return ValueTask.FromResult(context.Proceed());
        });
        lifecycle.AddAfterUpsert(_ =>
        {
            after++;
            return ValueTask.CompletedTask;
        });
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        var repository = new ReceiptStore();
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository), lifecycle: lifecycle);
        var entities = new[]
        {
            new ReceiptEntity { Id = "one", Value = "a" },
            new ReceiptEntity { Id = "two", Value = "b" }
        };

        var count = await facade.UpsertMany(entities);

        count.Should().Be(2);
        before.Should().Be(2);
        after.Should().Be(2);
        repository.WriteManyCalls.Should().Be(1);
        repository.WriteCalls.Should().Be(0);
        entities.Select(entity => entity.Value).Should().Equal("a-prepared", "b-prepared");
    }

    [Fact]
    public async Task Inexact_bulk_receipt_is_unknown_and_never_replayed()
    {
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        // A store's bulk write reports no count, so the inexact receipt is forged where one can be: a path decorator.
        var repository = new ReceiptStore();
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(new LyingPath(host.Path(repository)) { UpsertManyResult = 1 });

        var save = () => facade.UpsertMany(
        [
            new ReceiptEntity { Id = "one" },
            new ReceiptEntity { Id = "two" }
        ]);

        var failure = (await save.Should().ThrowAsync<BulkMutationReceiptRejectedException>()).Which;
        failure.Expected.Should().Be(2);
        failure.Reported.Should().Be(1);
        failure.CommitOutcome.Should().Be(Koan.Data.Abstractions.Failures.DataCommitOutcome.Unknown);
        repository.WriteManyCalls.Should().Be(1);
    }

    [Fact]
    public async Task Exact_upsert_outcome_is_served_by_the_store_path()
    {
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        var repository = new ReceiptStore();
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository));
        var entity = new ReceiptEntity { Id = "one", Value = "new" };

        var result = await ((IDataMutationOutcomes<ReceiptEntity, string>)facade)
            .UpsertWithOutcome(entity, default);

        result.Key.Should().Be("one");
        result.Outcome.Should().Be(MutationOutcome.Inserted);
        result.Entity.Should().BeSameAs(entity);
        result.CommitOutcome.Should().Be(Koan.Data.Abstractions.Failures.DataCommitOutcome.Committed);
    }

    [Fact]
    public async Task Delete_outcome_reports_missing_without_native_mutation()
    {
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        var repository = new ReceiptStore();
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository));

        var result = await ((IDataMutationOutcomes<ReceiptEntity, string>)facade)
            .DeleteWithOutcome("missing", default);

        result.Outcome.Should().Be(MutationOutcome.Missing);
        result.CommitOutcome.Should().Be(Koan.Data.Abstractions.Failures.DataCommitOutcome.NotCommitted);
    }

    [Fact]
    public async Task Conditional_replace_requires_capability_and_native_seam_before_dispatch()
    {
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        var unadvertised = new ReceiptStore();
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(unadvertised));

        var unsupported = () => facade.ConditionalReplace(
            new ReceiptEntity { Id = "one" }, Koan.Data.Abstractions.Filtering.LinqFilterCompiler.Compile<ReceiptEntity>(entity => entity.Value == "prior"));

        await unsupported.Should().ThrowAsync<NotSupportedException>();
        unadvertised.ConditionalCalls.Should().Be(0);

        var advertised = new ReceiptStore(advertiseConditional: true)
        {
            ConditionalResult = false
        };
        facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(advertised));
        var lostRace = await facade.ConditionalReplace(
            new ReceiptEntity { Id = "one" }, Koan.Data.Abstractions.Filtering.LinqFilterCompiler.Compile<ReceiptEntity>(entity => entity.Value == "prior"));

        lostRace.Should().BeFalse();
        advertised.ConditionalCalls.Should().Be(1);
    }

    [Fact]
    public async Task Load_lifecycle_observes_only_the_final_visible_page()
    {
        var observed = new List<string>();
        var lifecycle = new EntityLifecyclePlan<ReceiptEntity>();
        lifecycle.AddAfterLoad(context =>
        {
            observed.Add(context.Current.Id);
            return ValueTask.CompletedTask;
        });
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        var repository = new ReceiptStore
        {
            QueryResult = new RepositoryQueryResult<ReceiptEntity>
            {
                Items =
                [
                    new ReceiptEntity { Id = "discarded", Value = "other" },
                    new ReceiptEntity { Id = "visible", Value = "keep" },
                    new ReceiptEntity { Id = "later", Value = "keep" }
                ]
            }
        };
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository), lifecycle: lifecycle);
        var boundary = (IDataQueryBoundary<ReceiptEntity, string>)facade;
        var requested = QueryDefinition.All
            .Where(Filter.Eq(nameof(ReceiptEntity.Value), "keep"))
            .WithPagination(1, 1);
        var (adapterQuery, residual) = FilterPushdownCoordinator.Plan(
            requested,
            FilterSupport.None,
            typeof(ReceiptEntity));

        var candidates = await boundary.QueryCandidates(adapterQuery);
        var finalized = FilterPushdownCoordinator.Finalize(requested, adapterQuery, residual, candidates);
        await boundary.MaterializeVisible(finalized.Page);

        finalized.Page.Should().ContainSingle().Which.Id.Should().Be("visible");
        observed.Should().Equal("visible");
    }

    [Fact]
    public async Task Complete_batch_outcomes_follow_logical_builder_order()
    {
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        var repository = new ReceiptStore(advertiseAtomic: true);
        repository.Batch.Outcomes = true;
        repository.Batch.SaveResult = new BatchResult(1, 0, 0)
        {
            HasCompleteItemOutcomes = true,
            Items =
            [
                new BatchItemResult(0, BatchOperation.Add, BatchItemOutcome.Applied),
                new BatchItemResult(1, BatchOperation.Update, BatchItemOutcome.Conflict),
                new BatchItemResult(2, BatchOperation.Delete, BatchItemOutcome.Missing)
            ]
        };
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository));

        var result = await facade.CreateBatch()
            .Delete("gone")
            .Add(new ReceiptEntity { Id = "new" })
            .Update(new ReceiptEntity { Id = "existing" })
            .Save();

        result.Items.Select(item => (item.Index, item.Operation, item.Outcome)).Should().Equal(
            (0, BatchOperation.Delete, BatchItemOutcome.Missing),
            (1, BatchOperation.Add, BatchItemOutcome.Applied),
            (2, BatchOperation.Update, BatchItemOutcome.Conflict));
    }

    [Fact]
    public async Task Lifecycle_batch_reports_an_invisible_delete_as_missing_and_completes_the_visible_one()
    {
        var before = new List<string>();
        var after = new List<string>();
        var lifecycle = new EntityLifecyclePlan<ReceiptEntity>();
        lifecycle.AddBeforeRemove(context =>
        {
            before.Add(context.Current.Id);
            return ValueTask.FromResult(context.Proceed());
        });
        lifecycle.AddAfterRemove(context =>
        {
            after.Add(context.Current.Id);
            return ValueTask.CompletedTask;
        });
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        var repository = new ReceiptStore(advertiseAtomic: true);
        repository.Seed(new ReceiptEntity { Id = "visible" });
        repository.Batch.Outcomes = true;
        repository.Batch.SaveResult = new BatchResult(1, 0, 1)
        {
            HasCompleteItemOutcomes = true,
            Items =
            [
                new BatchItemResult(0, BatchOperation.Add, BatchItemOutcome.Applied),
                new BatchItemResult(1, BatchOperation.Delete, BatchItemOutcome.Applied)
            ]
        };
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository), lifecycle: lifecycle);

        var result = await facade.CreateBatch()
            .Delete("missing")
            .Add(new ReceiptEntity { Id = "new" })
            .Delete("visible")
            .Save();

        repository.Batch.Deleted.Should().Equal("visible");
        result.Items.Select(item => (item.Index, item.Operation, item.Outcome)).Should().Equal(
            (0, BatchOperation.Delete, BatchItemOutcome.Missing),
            (1, BatchOperation.Add, BatchItemOutcome.Applied),
            (2, BatchOperation.Delete, BatchItemOutcome.Applied));
        before.Should().Equal("visible");
        after.Should().Equal("visible");
    }

    [Fact]
    public async Task Lifecycle_batch_never_dispatches_ids_it_cannot_see()
    {
        var before = 0;
        var lifecycle = new EntityLifecyclePlan<ReceiptEntity>();
        lifecycle.AddBeforeRemove(context =>
        {
            before++;
            return ValueTask.FromResult(context.Proceed());
        });
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        var repository = new ReceiptStore(advertiseAtomic: true);
        repository.Batch.Outcomes = true;
        repository.Batch.SaveResult = new BatchResult(0, 0, 0) { HasCompleteItemOutcomes = true, Items = [] };
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository), lifecycle: lifecycle);

        var result = await facade.CreateBatch().Delete("foreign").Save();

        repository.Batch.Deleted.Should().BeEmpty("a remove Lifecycle never falls back to the raw caller ids");
        result.Deleted.Should().Be(0);
        result.Items.Select(item => item.Outcome).Should().Equal(BatchItemOutcome.Missing);
        before.Should().Be(0);
    }

    [Fact]
    public async Task Complete_batch_runs_after_remove_only_for_applied_deletes()
    {
        var after = new List<string>();
        var lifecycle = new EntityLifecyclePlan<ReceiptEntity>();
        lifecycle.AddAfterRemove(context =>
        {
            after.Add(context.Current.Id);
            return ValueTask.CompletedTask;
        });
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        var repository = new ReceiptStore(advertiseAtomic: true);
        repository.Seed(new ReceiptEntity { Id = "raced" }, new ReceiptEntity { Id = "kept" });
        repository.Batch.Outcomes = true;
        repository.Batch.SaveResult = new BatchResult(0, 0, 1)
        {
            HasCompleteItemOutcomes = true,
            Items =
            [
                new BatchItemResult(0, BatchOperation.Delete, BatchItemOutcome.Missing),
                new BatchItemResult(1, BatchOperation.Delete, BatchItemOutcome.Applied)
            ]
        };
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository), lifecycle: lifecycle);

        var result = await facade.CreateBatch().Delete("raced").Delete("kept").Save();

        result.Items.Select(item => item.Outcome).Should().Equal(BatchItemOutcome.Missing, BatchItemOutcome.Applied);
        after.Should().Equal("kept");
    }

    [Fact]
    public async Task Batch_without_item_outcomes_runs_no_after_remove_when_the_store_deleted_fewer_rows()
    {
        // NK-302: without per-item outcomes the count is the only fact; a shortfall cannot say which remove completed.
        var after = new List<string>();
        var lifecycle = new EntityLifecyclePlan<ReceiptEntity>();
        lifecycle.AddAfterRemove(context =>
        {
            after.Add(context.Current.Id);
            return ValueTask.CompletedTask;
        });
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        // "raced" is removed by someone else right after the Lifecycle reads it, so the store removes only "kept".
        var repository = new ReceiptStore { VanishAfterRead = ["raced"] };
        repository.Seed(new ReceiptEntity { Id = "raced" }, new ReceiptEntity { Id = "kept" });
        var facade = new EntityInterceptorPipeline<ReceiptEntity, string>(host.Path(repository), lifecycle: lifecycle);

        var act = () => facade.CreateBatch().Delete("raced").Delete("kept").Save();

        await act.Should().ThrowAsync<BatchReceiptRejectedException>().WithMessage("*1 of 2*");
        after.Should().BeEmpty("no remove can be shown to have completed");
    }

    [Fact]
    public async Task Generated_identity_propagates_to_caller_instances_across_cloned_writes()
    {
        await using var host = await SpecStores.Host(TestContext.Current.CancellationToken);
        var repository = new GeneratedIntStore();
        var pipeline = new EntityInterceptorPipeline<IntReceiptEntity, int>(
            host.Path(repository),
            fieldTransforms: new StorageFieldTransformPlan([new IntValueTransform()]));

        var upsertModel = new IntReceiptEntity { Value = "plain-1" };
        var upserted = await pipeline.Upsert(upsertModel);
        upserted.Should().BeSameAs(upsertModel);
        upsertModel.Id.Should().Be(1);
        upsertModel.Value.Should().Be("plain-1");

        var outcomeModel = new IntReceiptEntity { Value = "plain-2" };
        var outcomeResult = await ((IDataMutationOutcomes<IntReceiptEntity, int>)pipeline)
            .UpsertWithOutcome(outcomeModel, default);
        outcomeResult.Key.Should().Be(2);
        outcomeResult.Entity.Should().BeSameAs(outcomeModel);
        outcomeModel.Id.Should().Be(2);
        outcomeModel.Value.Should().Be("plain-2");

        var manyOne = new IntReceiptEntity { Value = "plain-3" };
        var manyTwo = new IntReceiptEntity { Value = "plain-4" };
        var manyCount = await pipeline.UpsertMany([manyOne, manyTwo]);
        manyCount.Should().Be(2);
        manyOne.Id.Should().Be(3);
        manyTwo.Id.Should().Be(4);
        manyOne.Value.Should().Be("plain-3");
        manyTwo.Value.Should().Be("plain-4");

        var batchAdd = new IntReceiptEntity { Value = "plain-5" };
        var batchUpdate = new IntReceiptEntity { Value = "plain-6" };
        await pipeline.CreateBatch().Add(batchAdd).Update(batchUpdate).Save();
        batchAdd.Id.Should().Be(5);
        batchUpdate.Id.Should().Be(6);
        batchAdd.Value.Should().Be("plain-5");
        batchUpdate.Value.Should().Be("plain-6");
    }

    private sealed class IntReceiptEntity : Entity<int>
    {
        [Identifier]
        public override int Id { get; set; }

        public string Value { get; set; } = string.Empty;
    }

    private sealed class IntValueTransform : IFieldTransformContributor, IFieldTransform
    {
        public string Id => "int-value-transform";
        public IFieldTransform? Build(Type entityType) => entityType == typeof(IntReceiptEntity) ? this : null;
        public void ApplyOnWrite(object entity) => ((IntReceiptEntity)entity).Value = "ENCODED";
        public void ApplyOnRead(object entity) { }
    }

    private sealed class GeneratedIntStore : SpecStore<IntReceiptEntity, int>, IStoreGeneratedIdentity
    {
        private int _nextId;

        public bool CanGenerate(Type keyType) => keyType == typeof(int);
        public ValueTask<bool> IdentityIsStoreGenerated(CancellationToken ct) => ValueTask.FromResult(true);

        // The store assigns the identity of a record written without one, on the record it was handed.
        public override Task Write(RecordKey<int> key, StoredRecord<IntReceiptEntity> record, ContainerName container, CancellationToken ct)
        {
            record.Entity.Value.Should().Be("ENCODED");
            if (record.Entity.Id == 0) record.Entity.Id = ++_nextId;
            return base.Write(key, record, container, ct);
        }
    }

    private sealed class ReceiptEntity : Entity<string>
    {
        [Identifier]
        public override string Id { get; set; } = string.Empty;

        public string Value { get; set; } = string.Empty;

        [Timestamp]
        public DateTimeOffset CreatedAt { get; set; }

        [Timestamp(OnSave = true)]
        public DateTimeOffset UpdatedAt { get; set; }
    }

    private sealed class ReceiptStore(
        bool advertiseAtomic = false,
        bool advertiseConditional = false,
        bool advertiseInsert = false) :
        SpecStore<ReceiptEntity, string>,
        ICapabilitySource,
        IBulkWrite<ReceiptEntity, string>,
        IBulkRead<ReceiptEntity, string>,
        IInsertOnly<ReceiptEntity, string>,
        IConditionalReplace<ReceiptEntity, string>,
        IAtomicBatch<ReceiptEntity, string>,
        IStoreQuery<ReceiptEntity, string>
    {
        public IReadOnlyList<ReceiptEntity?>? ReadManyResult { get; init; }
        public HashSet<string> VanishAfterRead { get; init; } = [];
        public int InsertCalls { get; private set; }
        public Func<ReceiptEntity, bool>? InsertResult { get; init; }
        public int WriteManyCalls { get; private set; }
        public List<ReceiptEntity> Written { get; } = [];
        public ReceiptBatch Batch { get; } = new();
        public bool ConditionalResult { get; init; }
        public int ConditionalCalls { get; private set; }
        public RepositoryQueryResult<ReceiptEntity>? QueryResult { get; init; }

        // The store declares each optional primitive it serves; a spec omits the ones it proves absent.
        public CapabilityBinding Capabilities => CapabilityBinding.Build(new object(), binding =>
        {
            binding.Add<IBulkWrite<ReceiptEntity, string>>(this);
            if (ReadManyResult is not null) binding.Add<IBulkRead<ReceiptEntity, string>>(this);
            if (advertiseInsert) binding.Add<IInsertOnly<ReceiptEntity, string>>(this);
            if (advertiseConditional) binding.Add<IConditionalReplace<ReceiptEntity, string>>(this);
            if (advertiseAtomic) binding.Add<IAtomicBatch<ReceiptEntity, string>>(this);
            if (QueryResult is not null) binding.Add<IStoreQuery<ReceiptEntity, string>>(this);
        });

        public override async Task<StoredRecord<ReceiptEntity>?> Read(RecordKey<string> key, ContainerName container, CancellationToken ct)
        {
            var record = await base.Read(key, container, ct);
            if (VanishAfterRead.Contains(key.Text)) Records.Remove(key.Text);
            return record;
        }

        public override Task Write(RecordKey<string> key, StoredRecord<ReceiptEntity> record, ContainerName container, CancellationToken ct)
        {
            Written.Add(record.Entity);
            return base.Write(key, record, container, ct);
        }

        int? IBulkWrite<ReceiptEntity, string>.MaxItems => null;

        public Task WriteMany(
            IReadOnlyList<(RecordKey<string> Key, StoredRecord<ReceiptEntity> Record)> records, ContainerName container, CancellationToken ct)
        {
            WriteManyCalls++;
            foreach (var (key, record) in records)
            {
                Written.Add(record.Entity);
                Records[key.Text] = record;
            }
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<StoredRecord<ReceiptEntity>?>> ReadMany(
            IReadOnlyList<RecordKey<string>> keys, ContainerName container, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<StoredRecord<ReceiptEntity>?>>(ReadManyResult!
                .Select(static entity => entity is null ? null : new StoredRecord<ReceiptEntity>(entity))
                .ToArray());

        public Task<bool> Insert(RecordKey<string> key, StoredRecord<ReceiptEntity> record, ContainerName container, CancellationToken ct)
        {
            InsertCalls++;
            var inserted = InsertResult!(record.Entity);
            if (inserted) Records[key.Text] = record;
            return Task.FromResult(inserted);
        }

        public Task<bool> Replace(
            RecordKey<string> key, StoredRecord<ReceiptEntity> record, Filter guard, ContainerName container, CancellationToken ct)
        {
            ConditionalCalls++;
            return Task.FromResult(ConditionalResult);
        }

        bool IAtomicBatch<ReceiptEntity, string>.ReportsItemOutcomes => Batch.Outcomes;

        public Task<BatchResult> WriteAtomic(
            IReadOnlyList<AtomicBatchMutation<ReceiptEntity, string>> mutations, ContainerName container, CancellationToken ct = default)
        {
            Batch.SaveCalls++;
            foreach (var mutation in mutations)
            {
                if (mutation.Operation == BatchOperation.Add) Batch.Added.Add(mutation.Record!.Entity);
                else if (mutation.Operation == BatchOperation.Update) Batch.Updated.Add(mutation.Record!.Entity);
                else if (mutation.Operation == BatchOperation.Delete) Batch.Deleted.Add(mutation.Key.Identity);
            }
            return Task.FromResult(Batch.SaveResult ?? new BatchResult(Batch.Added.Count, Batch.Updated.Count, Batch.Deleted.Count)
            {
                Atomicity = Batch.ResultAtomicity
            });
        }

        public FilterSupport FilterSupport => FilterSupport.None;
        public FilterExecutionProfile FilterExecution { get; } = new(FilterExecutionKind.InMemory);

        public Task<RepositoryQueryResult<ReceiptEntity>> Query(QueryDefinition query, ContainerName container, CancellationToken ct = default)
            => Task.FromResult(QueryResult!);

        public Task<CountResult> Count(QueryDefinition query, ContainerName container, CancellationToken ct = default)
            => Task.FromResult(CountResult.Exact(QueryResult!.Items.Count));
    }

    /// <summary>What the store's atomic batch primitive received and the receipt it returns.</summary>
    private sealed class ReceiptBatch
    {
        public List<ReceiptEntity> Added { get; } = [];
        public List<ReceiptEntity> Updated { get; } = [];
        public List<string> Deleted { get; } = [];
        public int SaveCalls { get; set; }
        public bool Outcomes { get; set; }
        public BatchAtomicity ResultAtomicity { get; set; }
        public BatchResult? SaveResult { get; set; }
    }

    /// <summary>
    /// A path decorator that forges receipts: a store's primitives answer only true/false or nothing, so a malformed
    /// receipt can come only from a decorated path, which the pipeline still refuses.
    /// </summary>
    private sealed class LyingPath(IStorePath<ReceiptEntity, string> inner) : DelegatingStorePath<ReceiptEntity, string>(inner)
    {
        public Func<MutationResult<ReceiptEntity, string>, MutationResult<ReceiptEntity, string>>? InsertReceipt { get; init; }
        public int? UpsertManyResult { get; init; }

        public override async Task<MutationResult<ReceiptEntity, string>> Insert(
            DataOperationContext operation, StoreCall call, ReceiptEntity model, CancellationToken ct)
        {
            var receipt = await base.Insert(operation, call, model, ct);
            return InsertReceipt is null ? receipt : InsertReceipt(receipt);
        }

        public override async Task<int> UpsertMany(
            DataOperationContext operation, StoreCall call, IEnumerable<ReceiptEntity> models, CancellationToken ct)
        {
            var written = await base.UpsertMany(operation, call, models, ct);
            return UpsertManyResult ?? written;
        }
    }
}
