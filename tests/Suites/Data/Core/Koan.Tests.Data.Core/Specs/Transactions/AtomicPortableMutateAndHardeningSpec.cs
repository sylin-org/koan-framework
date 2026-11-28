using System.ComponentModel.DataAnnotations;
using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core;
using Koan.Data.Core.Axes;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Tests.Data.Core.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Transactions;

/// <summary>
/// DATA-0177 &amp; SEC-0042 Seam 4: verifies <see cref="EntityContext.Atomic"/>, portable commands
/// (<see cref="IPortableCommand{TResult}"/>, <see cref="PortableCommandAttribute"/>, <c>SendPortable</c>),
/// <c>Entity.Mutate</c> (held / deferred / <c>[Version]</c> CAS loop), soft-delete <c>DeleteIf</c>,
/// <c>[Version]</c> hardening in <c>UpsertMany</c> and <c>Batch</c>, and non-null deleted SSE snapshots.
/// </summary>
public sealed class AtomicPortableMutateAndHardeningSpec
{
    [Fact]
    public async Task EntityContext_Atomic_uses_hold_on_Sqlite_and_coordinated_deferral_on_InMemory()
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(
            includeSqlite: true,
            extraSettings: new Dictionary<string, string?>
            {
                ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
                ["Koan:Data:Sources:Memory:Adapter"] = "inmemory",
            });
        using var partition = runtime.UsePartition();

        EntityContext.SupportsHeldTransaction().Should().BeTrue();
        var committed = await EntityContext.Atomic(async ct =>
        {
            var saved = await new TodoEntity { Title = "sqlite-atomic" }.Save(ct);
            return saved.Id;
        });
        (await TodoEntity.Get(committed))!.Title.Should().Be("sqlite-atomic");

        var rollback = () => EntityContext.Atomic(async ct =>
        {
            await new TodoEntity { Title = "sqlite-rolled-back" }.Save(ct);
            throw new InvalidOperationException("boom");
        });
        await rollback.Should().ThrowAsync<InvalidOperationException>();
        (await TodoEntity.Query(t => t.Title == "sqlite-rolled-back")).Should().BeEmpty();

        using (EntityContext.Source("Memory"))
        {
            EntityContext.SupportsHeldTransaction().Should().BeFalse();

            var memId = await EntityContext.Atomic(async ct =>
            {
                var saved = await new TodoEntity { Title = "mem-atomic" }.Save(ct);
                (await TodoEntity.Get(saved.Id, ct)).Should().BeNull("deferred until Atomic commits");
                return saved.Id;
            });
            (await TodoEntity.Get(memId))!.Title.Should().Be("mem-atomic");

            var memRollback = () => EntityContext.Atomic(async ct =>
            {
                await new TodoEntity { Title = "mem-rolled-back" }.Save(ct);
                throw new InvalidOperationException("mem-boom");
            });
            await memRollback.Should().ThrowAsync<InvalidOperationException>();
            (await TodoEntity.Query(t => t.Title == "mem-rolled-back")).Should().BeEmpty();
        }
    }

    [Fact]
    public async Task Portable_commands_fall_back_on_InMemory_while_plain_Send_stays_strict()
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(
            extraSettings: new Dictionary<string, string?>
            {
                ["Koan:Data:Sources:Default:Adapter"] = "inmemory",
            });
        using var partition = runtime.UsePartition();

        // Plain command via Send() remains strict.
        var strictOutcome = await new PlainSaveCommand("strict").Send();
        var strictFailed = strictOutcome.Should().BeOfType<Outcome<string>.Failed>().Which;
        strictFailed.Landed.Should().Be(DataCommitOutcome.NotDispatched);
        strictFailed.Cause.Should().BeOfType<NotSupportedException>();

        // Plain command via SendPortable() succeeds and honors custom clock.
        var fixedNow = new DateTimeOffset(2030, 5, 1, 12, 0, 0, TimeSpan.Zero);
        var portableOutcome = await new PlainSaveCommand("send-portable").SendPortable(new FixedClock(fixedNow), CancellationToken.None);
        var done1 = portableOutcome.Should().BeOfType<Outcome<string>.Done>().Which;
        (await TodoEntity.Get(done1.Result))!.Title.Should().Be($"send-portable@{fixedNow:O}");

        // IPortableCommand<T> works via plain Send().
        var ifaceOutcome = await new InterfacePortableCommand("iface").Send();
        var done2 = ifaceOutcome.Should().BeOfType<Outcome<string>.Done>().Which;
        (await TodoEntity.Get(done2.Result))!.Title.Should().Be("iface");

        // [PortableCommand] works via plain Send() and discards writes on Refusal.
        var attrDone = await new AttributePortableCommand("attr", refuse: false).Send();
        var done3 = attrDone.Should().BeOfType<Outcome<string>.Done>().Which;
        (await TodoEntity.Get(done3.Result))!.Title.Should().Be("attr");

        var attrRefused = await new AttributePortableCommand("should-not-persist", refuse: true).Send();
        attrRefused.Should().BeOfType<Outcome<string>.Refused>();
        (await TodoEntity.Query(t => t.Title == "should-not-persist")).Should().BeEmpty();
    }

    [Fact]
    public async Task Mutate_supports_Set_Inc_Append_RemoveItem_across_held_deferred_and_versioned_CAS()
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(includeSqlite: true);
        using var partition = runtime.UsePartition();

        // 1. SQLite held transaction path
        var sqliteDoc = await new MutateDoc
        {
            Label = "initial",
            IntCount = 1,
            LongCount = 10L,
            DecimalTotal = 2.5m,
            DoubleScore = 1.5,
            Tags = ["a", "b"],
            Badges = ["x"]
        }.Save();

        var updated = await MutateDoc.Mutate(sqliteDoc.Id, m => m
            .Set(x => x.Label, "updated")
            .Inc(x => x.IntCount, 4)
            .Inc(x => x.LongCount, 5L)
            .Inc(x => x.DecimalTotal, 1.25m)
            .Inc(x => x.DoubleScore, 0.5)
            .Append(x => x.Tags, "c")
            .RemoveItem(x => x.Tags, "a")
            .Append(x => x.Badges, "y")
            .RemoveItem(x => x.Badges, "x"));

        updated.Should().NotBeNull();
        updated!.Label.Should().Be("updated");
        updated.IntCount.Should().Be(5);
        updated.LongCount.Should().Be(15L);
        updated.DecimalTotal.Should().Be(3.75m);
        updated.DoubleScore.Should().Be(2.0);
        updated.Tags.Should().Equal("b", "c");
        updated.Badges.Should().Equal("y");

        // 2. Deferred EntityContext.Transaction path
        using (EntityContext.Transaction("mutate-deferred"))
        {
            (await MutateDoc.Mutate(sqliteDoc.Id, m => m.Inc(x => x.IntCount, 2))).Should().BeNull();
            (await MutateDoc.Get(sqliteDoc.Id))!.IntCount.Should().Be(5, "deferred mutate must wait until Commit");
            await EntityContext.Commit();
        }
        (await MutateDoc.Get(sqliteDoc.Id))!.IntCount.Should().Be(7);

        // 3. InMemory [Version] CAS retry loop (simulated concurrent conflict on first Upsert)
        var memDoc = await new MemoryVersionedMutateDoc { Counter = 10, Tags = ["one"] }.Save();
        memDoc.Version.Should().Be(1);

        var conflictedOnce = false;
        var retried = await MemoryVersionedMutateDoc.Mutate(memDoc.Id, m =>
        {
            if (!conflictedOnce)
            {
                conflictedOnce = true;
                // Simulate a concurrent writer bumping the stored version before our Upsert lands.
                var concurrent = MemoryVersionedMutateDoc.Get(memDoc.Id).GetAwaiter().GetResult()!;
                concurrent.Counter = 100;
                concurrent.Save().GetAwaiter().GetResult();
            }
            m.Inc(x => x.Counter, 5).Append(x => x.Tags, "two");
        });

        retried.Should().NotBeNull();
        retried!.Counter.Should().Be(105, "CAS retry re-reads the bumped version and applies the mutator");
        retried.Tags.Should().Equal("one", "two");
        retried.Version.Should().Be(3);
    }

    [Fact]
    public async Task SoftDelete_DeleteIf_honors_guard_and_HardDelete_bypass_performs_physical_delete()
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(includeSqlite: true);
        using var partition = runtime.UsePartition();

        var doc = await new SoftDeleteGuardDoc { Revision = 1, Title = "keep-or-soft-delete" }.Save();

        (await Data<SoftDeleteGuardDoc, string>.DeleteIf(doc.Id, d => d.Revision == 99))
            .Should().BeFalse("mismatched guard must not soft-delete");
        (await SoftDeleteGuardDoc.Get(doc.Id)).Should().NotBeNull();

        (await Data<SoftDeleteGuardDoc, string>.DeleteIf(doc.Id, d => d.Revision == 1))
            .Should().BeTrue("matching guard soft-deletes via ConditionalReplaceAsync");
        (await SoftDeleteGuardDoc.Get(doc.Id)).Should().BeNull("soft-deleted row is hidden from normal reads");

        using (SoftDeleteGuardDocAxis.WithDeleted())
        {
            (await SoftDeleteGuardDoc.Get(doc.Id)).Should().NotBeNull("soft delete must not physically remove the row");
            (await Data<SoftDeleteGuardDoc, string>.DeleteIf(doc.Id, d => d.Revision == 1))
                .Should().BeFalse("_notYetDeleted guard prevents re-soft-deleting an already-soft-deleted row");

            using (OperationOverrideBypass.Enter(typeof(SoftDeleteGuardDoc), doc.Id))
            {
                (await Data<SoftDeleteGuardDoc, string>.DeleteIf(doc.Id, d => d.Revision == 1))
                    .Should().BeTrue("HardDelete bypass runs physical conditional delete");
            }

            (await SoftDeleteGuardDoc.Get(doc.Id)).Should().BeNull("physical conditional delete purged the row");
        }
    }

    [Fact]
    public async Task Version_token_is_enforced_and_restored_on_conflict_in_UpsertMany_and_Batch()
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(includeSqlite: true);
        using var partition = runtime.UsePartition();

        var d1 = new VersionedSqliteDoc { Title = "one" };
        var d2 = new VersionedSqliteDoc { Title = "two" };
        await Data<VersionedSqliteDoc, string>.UpsertMany([d1, d2]);
        d1.Version.Should().Be(1);
        d2.Version.Should().Be(1);

        // Advance d1 to v2 in store
        d1.Title = "one-v2";
        await d1.Save();
        d1.Version.Should().Be(2);

        // Stale copy in UpsertMany must refuse with concurrency conflict and restore token
        var staleMany = new VersionedSqliteDoc { Id = d1.Id, Version = 1, Title = "stale-many" };
        var actMany = () => Data<VersionedSqliteDoc, string>.UpsertMany([staleMany]);
        var refusalMany = (await actMany.Should().ThrowAsync<Refusal>()).Which;
        refusalMany.Reason.Kind.Should().Be(ReasonKind.Conflict);
        refusalMany.Reason.Word.Should().Be("concurrency");
        staleMany.Version.Should().Be(1, "failed UpsertMany must restore expected token");
        (await VersionedSqliteDoc.Get(d1.Id))!.Title.Should().Be("one-v2");

        // Stale copy in Batch().Update(entity).Save() must refuse with concurrency conflict and restore token
        var staleBatch = new VersionedSqliteDoc { Id = d1.Id, Version = 1, Title = "stale-batch" };
        var actBatch = () => VersionedSqliteDoc.Batch().Update(staleBatch).Save();
        var refusalBatch = (await actBatch.Should().ThrowAsync<Refusal>()).Which;
        refusalBatch.Reason.Kind.Should().Be(ReasonKind.Conflict);
        refusalBatch.Reason.Word.Should().Be("concurrency");
        staleBatch.Version.Should().Be(1, "failed Batch must restore expected token");
        (await VersionedSqliteDoc.Get(d1.Id))!.Version.Should().Be(2);

        // Valid Batch update and Update(id, mutate) advance version cleanly
        var batchResult = await VersionedSqliteDoc.Batch()
            .Update(d1.Id, doc => doc.Title = "one-v3")
            .Update(d2)
            .Save();
        batchResult.Updated.Should().Be(2);
        d2.Version.Should().Be(2);
        (await VersionedSqliteDoc.Get(d1.Id))!.Version.Should().Be(3);
    }

    [Fact]
    public async Task StreamChanges_Delete_and_DeleteMany_and_Batch_Delete_emit_non_null_prior_snapshots()
    {
        var sink = new RecordingChangeSink();
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(
            includeSqlite: true,
            configureServices: services => services.AddSingleton<IEntityChangeSink>(sink));
        using var partition = runtime.UsePartition();

        var a = await new StreamedEntity { Name = "alpha" }.Save();
        var b = await new StreamedEntity { Name = "beta" }.Save();
        var c = await new StreamedEntity { Name = "gamma" }.Save();
        sink.Clear();

        await StreamedEntity.Remove(a.Id);
        await Data<StreamedEntity, string>.DeleteMany([b.Id]);
        await StreamedEntity.Batch().Delete(c.Id).Save();

        sink.Changes.Should().HaveCount(3);
        sink.Changes.Select(x => (x.Kind, (x.Entity as StreamedEntity)?.Name)).Should().Equal(
            (EntityChangeKind.Deleted, "alpha"),
            (EntityChangeKind.Deleted, "beta"),
            (EntityChangeKind.Deleted, "gamma"));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed record PlainSaveCommand(string Prefix) : ICommand<string>
    {
        public async Task<Outcome<string>> Run(CancellationToken ct)
        {
            var todo = await new TodoEntity { Title = $"{Prefix}@{EntityContext.Clock.GetUtcNow():O}" }.Save(ct);
            return new Outcome<string>.Done(todo.Id);
        }
    }

    private sealed record InterfacePortableCommand(string Title) : IPortableCommand<string>
    {
        public async Task<Outcome<string>> Run(CancellationToken ct)
        {
            var todo = await new TodoEntity { Title = Title }.Save(ct);
            return new Outcome<string>.Done(todo.Id);
        }
    }

    [PortableCommand]
    private sealed record AttributePortableCommand(string Title, bool refuse) : ICommand<string>
    {
        public async Task<Outcome<string>> Run(CancellationToken ct)
        {
            var todo = await new TodoEntity { Title = Title }.Save(ct);
            if (refuse) throw new Refusal(Reason.Invalid("refuse", "explicit refusal"));
            return new Outcome<string>.Done(todo.Id);
        }
    }

    [DataAdapter("sqlite")]
    private sealed class MutateDoc : Entity
    {
        public string Label { get; set; } = "";
        public int IntCount { get; set; }
        public long LongCount { get; set; }
        public decimal DecimalTotal { get; set; }
        public double DoubleScore { get; set; }
        public List<string> Tags { get; set; } = new();
        public string[] Badges { get; set; } = [];
    }

    [DataAdapter("inmemory")]
    private sealed class MemoryVersionedMutateDoc : Entity
    {
        [Version]
        public long Version { get; set; }
        public int Counter { get; set; }
        public List<string> Tags { get; set; } = new();
    }

    [DataAdapter("sqlite")]
    private sealed class VersionedSqliteDoc : Entity
    {
        public string Title { get; set; } = "";

        [Version]
        public long Version { get; set; }
    }

    [DataAdapter("sqlite")]
    public sealed class SoftDeleteGuardDoc : Entity
    {
        public int Revision { get; set; }
        public string Title { get; set; } = "";
    }

    public sealed class SoftDeleteGuardDocAxis : IDataAxis
    {
        private static readonly AsyncLocal<bool> IncludeDeleted = new();
        private static readonly Filter HideDeleted = Filter.Any(
            Filter.On(FieldPath.Of("__soft_del_guard"), FilterOperator.Exists, FilterValue.Of(false)),
            Filter.On(FieldPath.Of("__soft_del_guard"), FilterOperator.Ne, FilterValue.Of(true)));

        public static IDisposable WithDeleted()
        {
            var prev = IncludeDeleted.Value;
            IncludeDeleted.Value = true;
            return new Scope(prev);
        }

        private sealed class Scope(bool prev) : IDisposable
        {
            public void Dispose() => IncludeDeleted.Value = prev;
        }

        public void Declare(Axis axis) => axis
            .Named("soft-delete-guard-doc")
            .AppliesTo(static t => t == typeof(SoftDeleteGuardDoc))
            .Field("__soft_del_guard", static () => null, typeof(bool))
            .Reads(static _ => IncludeDeleted.Value ? null : HideDeleted)
            .OnDelete(Logical.SetTrue("__soft_del_guard"));
    }

    [StreamChanges]
    [DataAdapter("sqlite")]
    private sealed class StreamedEntity : Entity
    {
        public string Name { get; set; } = "";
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
}
