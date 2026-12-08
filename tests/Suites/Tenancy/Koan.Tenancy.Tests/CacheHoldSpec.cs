using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Cache.Abstractions.Policies;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Transactions;
using Koan.Tenancy.Tests.Support;
using Xunit;

namespace Koan.Tenancy.Tests;

/// <summary>
/// DATA-0166: a held transaction's rows are visible to its own flow alone and may yet roll back, so the shared Entity
/// cache must neither answer for them nor learn of them before the commit. Through a real <c>AddKoan()</c> boot on SQLite,
/// the one suite that composes Koan.Cache with that route.
/// </summary>
public sealed class CacheHoldSpec
{
    [HostScoped]
    [Cacheable(300)]
    public sealed class HeldCachedNote : Entity
    {
        public string Title { get; set; } = "";
    }

    [HostScoped]
    [Cacheable(300)]
    public sealed class HeldCachedClaim : Entity
    {
        [Index(Name = "ix_held_cached_claim_code", Unique = true)] public string Code { get; set; } = "";
        public string Title { get; set; } = "";
    }

    private static IReadOnlyDictionary<string, string?> Posture => new Dictionary<string, string?> { ["Koan:Tenancy:Posture"] = "Closed" };

    /// <summary>
    /// A read from a flow of its own: it does not inherit the hold, and it goes through the shared cache. Suppressing
    /// the flow drops the host too, so the new flow enters the same host explicitly.
    /// </summary>
    private static Task<HeldCachedNote?> ReadOutside(string id, string partition)
    {
        var host = Koan.Core.Hosting.App.AppHost.Current!;
        using (ExecutionContext.SuppressFlow())
            return Task.Run(async () =>
            {
                using var scope = Koan.Core.Hosting.App.AppHost.PushScope(host);
                using (EntityContext.Partition(partition)) return await HeldCachedNote.Get(id);
            });
    }

    [Fact]
    public async Task Inside_a_hold_a_read_sees_its_own_write_while_other_flows_read_the_committed_value_and_the_commit_retires_it()
    {
        await using var runtime = await TenancyRuntimeFixture.Create(extraSettings: Posture);
        runtime.ResetEntityCaches();
        var partition = "p" + Guid.CreateVersion7().ToString("n");
        using var _ = EntityContext.Partition(partition);
        var note = await new HeldCachedNote { Title = "committed" }.Save();
        (await HeldCachedNote.Get(note.Id))!.Title.Should().Be("committed", "this read primes the shared cache");

        using (await EntityContext.Hold("cached"))
        {
            note.Title = "held";
            await note.Save();
            (await HeldCachedNote.Get(note.Id))!.Title.Should().Be("held", "a cache hit must not answer for the hold's own write");
            (await ReadOutside(note.Id, partition))!.Title.Should().Be("committed", "the hold's write is not committed");
            await EntityContext.Commit();
        }

        (await HeldCachedNote.Get(note.Id))!.Title.Should().Be("held", "the commit retired the cached entry");
        (await ReadOutside(note.Id, partition))!.Title.Should().Be("held");
    }

    [Fact]
    public async Task An_atomic_commit_that_fails_leaves_nothing_in_the_cache_and_one_that_lands_retires_what_it_wrote()
    {
        await using var runtime = await TenancyRuntimeFixture.Create(extraSettings: Posture);
        runtime.ResetEntityCaches();
        var partition = "p" + Guid.CreateVersion7().ToString("n");
        using var _ = EntityContext.Partition(partition);
        var code = "code-" + Guid.CreateVersion7().ToString("n");
        await new HeldCachedClaim { Code = code, Title = "taken" }.Save();
        var ghost = new HeldCachedNote { Title = "never landed" };

        var failing = async () =>
        {
            using (EntityContext.Transaction("fails", TransactionGuarantee.Atomic))
            {
                await ghost.Save();
                await new HeldCachedClaim { Code = code, Title = "collides" }.Save();
                await EntityContext.Commit();
            }
        };
        await failing.Should().ThrowAsync<Exception>();
        (await HeldCachedNote.Get(ghost.Id)).Should().BeNull("a row its commit rolled back was never written, and the cache must not say otherwise");

        var note = await new HeldCachedNote { Title = "committed" }.Save();
        (await HeldCachedNote.Get(note.Id))!.Title.Should().Be("committed", "this read primes the shared cache");
        using (EntityContext.Transaction("lands", TransactionGuarantee.Atomic))
        {
            note.Title = "landed";
            await note.Save();
            await EntityContext.Commit();
        }

        (await HeldCachedNote.Get(note.Id))!.Title.Should().Be("landed", "the commit retired the cached entry");
    }

    [Fact]
    public async Task A_save_reports_its_outcome_on_a_cached_entity_and_the_cache_follows_it()
    {
        await using var runtime = await TenancyRuntimeFixture.Create(extraSettings: Posture);
        runtime.ResetEntityCaches();
        var partition = "p" + Guid.CreateVersion7().ToString("n");
        using var _ = EntityContext.Partition(partition);
        var note = new HeldCachedNote { Title = "first" };

        (await note.SaveWithOutcome()).Outcome.Should().Be(MutationOutcome.Inserted);
        (await HeldCachedNote.Get(note.Id))!.Title.Should().Be("first", "this read primes the shared cache");
        note.Title = "second";
        var updated = await note.SaveWithOutcome();
        updated.Outcome.Should().Be(MutationOutcome.Updated);
        updated.CommitOutcome.Should().Be(DataCommitOutcome.Committed);
        (await HeldCachedNote.Get(note.Id))!.Title.Should().Be("second", "the outcome retired the cached entry");

        using (await EntityContext.Hold("cached outcome"))
        {
            note.Title = "held";
            var held = await note.SaveWithOutcome();
            held.Outcome.Should().Be(MutationOutcome.Updated);
            held.CommitOutcome.Should().Be(DataCommitOutcome.NotCommitted);
            (await HeldCachedNote.Get(note.Id))!.Title.Should().Be("held");
            (await ReadOutside(note.Id, partition))!.Title.Should().Be("second", "the hold's write is not committed");
            await EntityContext.Commit();
        }

        (await HeldCachedNote.Get(note.Id))!.Title.Should().Be("held", "the commit retired the cached entry");
        (await ReadOutside(note.Id, partition))!.Title.Should().Be("held");
    }

    [Fact]
    public async Task A_failed_batch_inside_a_hold_leaves_the_store_and_the_cache_agreeing()
    {
        await using var runtime = await TenancyRuntimeFixture.Create(extraSettings: Posture);
        runtime.ResetEntityCaches();
        using var _ = EntityContext.Partition("p" + Guid.CreateVersion7().ToString("n"));
        var claim = await new HeldCachedClaim { Code = "taken", Title = "committed" }.Save();
        (await HeldCachedClaim.Get(claim.Id))!.Title.Should().Be("committed", "this read primes the shared cache");

        using (await EntityContext.Hold("failed batch"))
        {
            var batch = () => Data<HeldCachedClaim, string>.Batch()
                .Add(new HeldCachedClaim { Id = claim.Id, Code = "taken", Title = "never" })
                .Add(new HeldCachedClaim { Code = "taken", Title = "conflict" })
                .Save();
            await batch.Should().ThrowAsync<UniqueValueConflictException>();
            await EntityContext.Commit();
        }

        using (EntityContext.NoCache())
            (await HeldCachedClaim.Get(claim.Id))!.Title.Should().Be("committed", "nothing of the batch landed");
        (await HeldCachedClaim.Get(claim.Id))!.Title.Should().Be("committed");
    }

    [Fact]
    public async Task A_successful_batch_inside_a_hold_retires_its_entries_at_the_commit()
    {
        await using var runtime = await TenancyRuntimeFixture.Create(extraSettings: Posture);
        runtime.ResetEntityCaches();
        var partition = "p" + Guid.CreateVersion7().ToString("n");
        using var _ = EntityContext.Partition(partition);
        var note = await new HeldCachedNote { Title = "committed" }.Save();
        (await HeldCachedNote.Get(note.Id))!.Title.Should().Be("committed", "this read primes the shared cache");

        using (await EntityContext.Hold("batch"))
        {
            await Data<HeldCachedNote, string>.Batch().Update(new HeldCachedNote { Id = note.Id, Title = "batched" }).Save();
            (await ReadOutside(note.Id, partition))!.Title.Should().Be("committed");
            await EntityContext.Commit();
        }

        (await HeldCachedNote.Get(note.Id))!.Title.Should().Be("batched");
    }

    [Fact]
    public async Task A_rolled_back_hold_leaves_no_phantom_in_the_cache()
    {
        await using var runtime = await TenancyRuntimeFixture.Create(extraSettings: Posture);
        runtime.ResetEntityCaches();
        var partition = "p" + Guid.CreateVersion7().ToString("n");
        using var _ = EntityContext.Partition(partition);
        var existing = await new HeldCachedNote { Title = "committed" }.Save();
        var created = new HeldCachedNote { Title = "never committed" };

        using (await EntityContext.Hold("rolled back"))
        {
            await created.Save();
            (await HeldCachedNote.Get(created.Id)).Should().NotBeNull();
            existing.Title = "never committed";
            await existing.Save();
            (await HeldCachedNote.Get(existing.Id))!.Title.Should().Be("never committed");
            await EntityContext.Rollback();
        }

        (await HeldCachedNote.Get(created.Id)).Should().BeNull("a read inside the hold must not have seeded the cache");
        (await HeldCachedNote.Get(existing.Id))!.Title.Should().Be("committed", "a write inside the hold must not have seeded the cache");
    }
}
