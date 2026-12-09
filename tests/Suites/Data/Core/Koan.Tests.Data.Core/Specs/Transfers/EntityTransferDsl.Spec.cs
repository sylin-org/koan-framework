using System.Collections.Concurrent;
using Koan.Core.Capabilities;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Transfers;
using Koan.Data.Core.Querying;
using Koan.Tests.Data.Core.Support;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Transfers;

/// <summary>
/// The transfer DSL over a fake store. One host per shape (<see cref="TransferHosts"/>): every test resets the rows and
/// the store's knobs, not the host. A test whose store declares a different capability boots a host of its own,
/// because what a store declares compiles once per host.
/// </summary>
public sealed class EntityTransferDslSpec : IClassFixture<EntityTransferDslSpec.TransferHosts>
{
    private readonly ITestOutputHelper _output;
    private readonly TransferHosts _hosts;

    public EntityTransferDslSpec(TransferHosts hosts, ITestOutputHelper output)
    {
        _hosts = hosts ?? throw new ArgumentNullException(nameof(hosts));
        _output = output ?? throw new ArgumentNullException(nameof(output));
    }

    [Fact]
    public async Task Copy_ToPartition_CopiesFilteredEntities()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);

        runtime.BindHost();

        using (runtime.UsePartition("active"))
        {
            await new TransferTodo { Title = "A", Active = true, UpdatedAt = DateTime.UtcNow }.Save();
            await new TransferTodo { Title = "B", Active = false, UpdatedAt = DateTime.UtcNow }.Save();
        }

        var audits = new List<TransferAuditBatch>();
        var result = await TransferTodo.Copy(p => p.Active)
            .From(partition: "active")
            .To(partition: "inactive")
            .Audit(audits.Add)
            .Run();

        result.Kind.Should().Be(TransferKind.Copy);
        result.CopiedCount.Should().Be(1);
        result.DeletedCount.Should().Be(0);
        result.ReadCount.Should().Be(1);
        result.Warnings.Should().BeEmpty();
        audits.Should().NotBeEmpty();
        audits.Last().IsSummary.Should().BeTrue();

        using (runtime.UsePartition("inactive"))
        {
            var items = await TransferTodo.All();
            items.Should().ContainSingle(x => x.Title == "A");
        }

        using (runtime.UsePartition("active"))
        {
            var items = await TransferTodo.All();
            items.Should().HaveCount(2);
        }
    }

    [Fact]
    public async Task Copy_Predicate_AppliesFilter()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);

        runtime.BindHost();

        await new TransferTodo { Title = "keep", Active = true, UpdatedAt = DateTime.UtcNow }.Save();
        await new TransferTodo { Title = "drop", Active = true, UpdatedAt = DateTime.UtcNow }.Save();

        var result = await TransferTodo.Copy(todo => todo.Title == "keep")
            .To(partition: "filtered")
            .Run();

        result.CopiedCount.Should().Be(1);

        using (runtime.UsePartition("filtered"))
        {
            var items = await TransferTodo.All();
            items.Should().ContainSingle(t => t.Title == "keep");
        }
    }

    [Fact]
    public async Task Move_DefaultStrategy_RemovesFromSource()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);

        runtime.BindHost();

        using (runtime.UsePartition("hot"))
        {
            for (var i = 0; i < 3; i++)
            {
                await new TransferTodo { Title = $"Item {i}", Active = true, UpdatedAt = DateTime.UtcNow }.Save();
            }
        }

        var result = await TransferTodo.Move(p => true)
            .From(partition: "hot")
            .To(partition: "archive")
            .Run();

        result.Kind.Should().Be(TransferKind.Move);
        result.CopiedCount.Should().Be(3);
        result.DeletedCount.Should().Be(3);

        using (runtime.UsePartition("hot"))
        {
            (await TransferTodo.All()).Should().BeEmpty();
        }

        using (runtime.UsePartition("archive"))
        {
            (await TransferTodo.All()).Should().HaveCount(3);
        }
    }

    /// <summary>
    /// NK-277. Two specs named a batched and a synced delete strategy that do not exist; both ran the one deferred delete.
    /// A Move copies every batch first and deletes only after the last destination write.
    /// </summary>
    [Fact]
    public async Task Move_DeletesOnlyAfterCopyCompletes_WithBatchOfOne()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);

        runtime.BindHost();

        using (runtime.UsePartition("batch"))
        {
            for (var i = 0; i < 4; i++)
            {
                await new TransferTodo { Title = $"Batch {i}", Active = true, UpdatedAt = DateTime.UtcNow }.Save();
            }
        }

        var repository = runtime.Services.GetRequiredService<TransferAdapterFactory>()
            .Repository<TransferTodo>();
        repository.ResetObservations();

        var result = await TransferTodo.Move()
            .From(partition: "batch")
            .To(partition: "dest")
            .Batch(1)
            .Run();

        result.CopiedCount.Should().Be(4);
        result.DeletedCount.Should().Be(4);
        repository.Calls.Count(call => call == "upsert:dest").Should().Be(4, "each batch of one is its own destination write");
        repository.Calls.Count(call => call == "delete:batch").Should().Be(4);
        repository.Calls.FindLastIndex(call => call == "upsert:dest")
            .Should().BeLessThan(repository.Calls.FindIndex(call => call == "delete:batch"),
                "no source row is deleted before the last destination write");

        using (runtime.UsePartition("batch"))
        {
            (await TransferTodo.All()).Should().BeEmpty();
        }
    }

    [Fact]
    public async Task Mirror_Push_SynchronizesToTarget()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);

        runtime.BindHost();

        await new TransferTodo { Title = "primary", Active = true, UpdatedAt = DateTime.UtcNow }.Save();

        var result = await TransferTodo.Mirror()
            .To(partition: "mirror")
            .Run();

        result.Kind.Should().Be(TransferKind.Mirror);
        result.CopiedCount.Should().Be(1);
        result.DeletedCount.Should().Be(0);

        using (runtime.UsePartition("mirror"))
        {
            (await TransferTodo.All()).Should().ContainSingle(x => x.Title == "primary");
        }
    }

    [Fact]
    public async Task Mirror_Pull_SynchronizesBackToDefault()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);

        runtime.BindHost();

        using (runtime.UsePartition("mirror"))
        {
            await new TransferTodo { Title = "remote", Active = true, UpdatedAt = DateTime.UtcNow }.Save();
        }

        var result = await TransferTodo.Mirror(mode: MirrorMode.Pull)
            .To(partition: "mirror")
            .Run();

        result.CopiedCount.Should().Be(1);

        var all = await TransferTodo.All();
        all.Should().ContainSingle(x => x.Title == "remote");
    }

    /// <summary>
    /// NK-252. A Pull writes into From(), and its batch audits used to report From and To swapped while the summary
    /// reported them as declared; neither said which store or container was used. Every event now carries the declared
    /// From and To, a direction, and the places both sides resolved to, and the result says how the source was read.
    /// </summary>
    [Theory]
    [InlineData(MirrorMode.Push, TransferDirection.IntoDestination)]
    [InlineData(MirrorMode.Pull, TransferDirection.IntoSource)]
    public async Task Mirror_ReportsDeclaredSidesADirectionAndTheResolvedPlaces(
        MirrorMode mode,
        TransferDirection written)
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        var authoritative = mode == MirrorMode.Push ? "active" : "mirror";
        using (runtime.UsePartition(authoritative))
            await new TransferTodo { Title = "only", Active = true }.Save();

        var audits = new List<TransferAuditBatch>();
        var result = await TransferTodo.Mirror(mode)
            .From(partition: "active")
            .To(partition: "mirror")
            .Audit(audits.Add)
            .Run();

        result.CopiedCount.Should().Be(1);
        result.ResolvedFrom.Should().Be(new TransferEndpoint("Default", TransferAdapterFactory.ProviderId, "TransferTodo#active"));
        result.ResolvedTo.Should().Be(new TransferEndpoint("Default", TransferAdapterFactory.ProviderId, "TransferTodo#mirror"));
        result.ReadStrategy.Should().Be(TransferReadStrategy.Streamed);
        audits.Should().OnlyContain(audit => audit.From.Partition == "active" && audit.To.Partition == "mirror");
        audits.Should().OnlyContain(audit => audit.ResolvedFrom == result.ResolvedFrom && audit.ResolvedTo == result.ResolvedTo);
        audits.Where(audit => !audit.IsSummary).Should().ContainSingle()
            .Which.Direction.Should().Be(written);
    }

    [Fact]
    public async Task Mirror_Bidirectional_UsesTimestampForResolution()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);

        runtime.BindHost();

        var primary = await new TransferTodo { Title = "v1", Active = true, UpdatedAt = DateTime.UtcNow.AddMinutes(-2) }.Save();

        using (runtime.UsePartition("reporting"))
        {
            await new TransferTodo { Id = primary.Id, Title = "v2", Active = true, UpdatedAt = DateTime.UtcNow }.Save();
        }

        var result = await TransferTodo.Mirror(mode: MirrorMode.Bidirectional)
            .To(partition: "reporting")
            .Run();

        result.Conflicts.Should().BeEmpty();

        var updated = await TransferTodo.Get(primary.Id);
        updated.Should().NotBeNull();
        updated!.Title.Should().Be("v2");

        using (runtime.UsePartition("reporting"))
        {
            var target = await TransferTodo.Get(primary.Id);
            target.Should().NotBeNull();
            target!.Title.Should().Be("v2");
        }
    }

    [Fact]
    public async Task Mirror_Bidirectional_WithoutTimestamp_ReportsConflicts()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);

        runtime.BindHost();

        var baseNote = await new BasicNote { Content = "default" }.Save();

        using (runtime.UsePartition("secondary"))
        {
            await new BasicNote { Id = baseNote.Id, Content = "secondary" }.Save();
        }

        var result = await BasicNote.Mirror(mode: MirrorMode.Bidirectional)
            .To(partition: "secondary")
            .Run();

        result.Conflicts.Should().NotBeEmpty();
        result.CopiedCount.Should().Be(0);
        result.Warnings.Should().Contain(w => w.Contains("No [Timestamp]"));

        var defaultNote = await BasicNote.Get(baseNote.Id);
        defaultNote.Should().NotBeNull();
        defaultNote!.Content.Should().Be("default");
    }

    /// <summary>NK-111: the documented guarantee of MirrorMode.Bidirectional. It never deletes, so a removed row returns.</summary>
    [Fact]
    public async Task Mirror_Bidirectional_DoesNotPropagateDeletes()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        await new BasicNote { Id = "kept-elsewhere", Content = "both" }.Save();
        using (runtime.UsePartition("secondary")) await new BasicNote { Id = "kept-elsewhere", Content = "both" }.Save();
        await BasicNote.Remove("kept-elsewhere");

        var result = await BasicNote.Mirror(MirrorMode.Bidirectional).To(partition: "secondary").Run();

        result.DeletedCount.Should().Be(0);
        (await BasicNote.Get("kept-elsewhere")).Should().NotBeNull("the other side's row came back");
    }

    /// <summary>
    /// NK-108. Past Batch() unresolved overlaps the bidirectional mirror threw, after the target had already received
    /// the source-only rows of earlier batches and before the target-only rows reached the source. It now finishes the
    /// run, lists the first Batch() conflicts and says how many it left out.
    /// </summary>
    [Fact]
    public async Task Mirror_Bidirectional_PastTheConflictBound_FinishesAndReportsTheFirstConflicts()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        foreach (var id in new[] { "o1", "o2", "o3" })
        {
            await new BasicNote { Id = id, Content = "default" }.Save();
            using (runtime.UsePartition("secondary")) await new BasicNote { Id = id, Content = "secondary" }.Save();
        }
        await new BasicNote { Id = "s1", Content = "source-only" }.Save();
        using (runtime.UsePartition("secondary")) await new BasicNote { Id = "t1", Content = "target-only" }.Save();

        var result = await BasicNote.Mirror(MirrorMode.Bidirectional)
            .To(partition: "secondary")
            .Batch(2)
            .Run();

        result.Conflicts.Select(conflict => conflict.Id).Should().Equal("o1", "o2");
        result.Warnings.Should().Contain(warning => warning.Contains("3 overlapping identities were left unresolved"));
        result.CopiedCount.Should().Be(2, "the source-only and target-only rows both cross");
        (await BasicNote.Get("t1")).Should().NotBeNull();
        using (runtime.UsePartition("secondary")) (await BasicNote.Get("s1")).Should().NotBeNull();
        (await BasicNote.Get("o3"))!.Content.Should().Be("default", "an unresolved overlap changes neither side");
    }

    /// <summary>
    /// NK-001. When the target wins, the bidirectional mirror writes the target's row into the source. It used to
    /// journal the whole entity through lossy JSON (defaults omitted, dictionary keys recased, no non-public setters,
    /// seeded collections appended), so the source received a degraded copy. The winner must arrive intact.
    /// </summary>
    [Theory]
    [InlineData(MirrorConflict.Destination)]
    [InlineData(MirrorConflict.Latest)]
    public async Task Mirror_Bidirectional_TargetWinsWritesTheTargetRowIntact(MirrorConflict policy)
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        var source = new MirrorFlag { Enabled = true, Tags = ["source"], UpdatedAt = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
        source.AssignOwner("source-owner");
        source = await source.Save();

        using (runtime.UsePartition("secondary"))
        {
            var target = new MirrorFlag
            {
                Id = source.Id,
                Enabled = false,
                Meta = new Dictionary<string, string> { ["SeoTitle"] = "target" },
                Tags = ["target"],
                UpdatedAt = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            };
            target.AssignOwner("target-owner");
            await target.Save();
        }

        var result = await MirrorFlag.Mirror(MirrorMode.Bidirectional)
            .To(partition: "secondary")
            .Conflict(policy)
            .Run();

        result.Conflicts.Should().BeEmpty();
        var mirrored = await MirrorFlag.Get(source.Id);
        mirrored.Should().NotBeNull();
        using var scope = new AwesomeAssertions.Execution.AssertionScope();
        mirrored!.Enabled.Should().BeFalse("a stored default must not come back as the initializer");
        mirrored.Owner.Should().Be("target-owner", "a non-public setter must be restored");
        mirrored.Meta.Should().ContainKey("SeoTitle", "dictionary keys are data and keep their case");
        mirrored.Tags.Should().Equal(["target"], "a stored collection replaces the seeded one");
    }

    /// <summary>
    /// NK-018. Latest took the first [Timestamp] property, whatever its kind. With a set-once CreatedAt declared
    /// before the OnSave UpdatedAt (Koan's own Identity shape), copies compared equal and edits never reconciled.
    /// </summary>
    [Fact]
    public async Task Mirror_Latest_ComparesTheOnSaveTimestampNotTheCreationStamp()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        var created = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var source = await new AuditedNote { Content = "original", CreatedAt = created }.Save();
        await Task.Delay(20);
        using (runtime.UsePartition("secondary"))
            await new AuditedNote { Id = source.Id, Content = "edited later", CreatedAt = created }.Save();

        var result = await AuditedNote.Mirror(MirrorMode.Bidirectional).To(partition: "secondary").Run();

        result.Conflicts.Should().BeEmpty();
        result.CopiedCount.Should().Be(1, "the later edit wins and is written back");
        (await AuditedNote.Get(source.Id))!.Content.Should().Be("edited later");
    }

    [Fact]
    public async Task Mirror_Latest_WithTwoOnSaveTimestamps_ReportsTheOverlapInsteadOfGuessing()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        var source = await new TwiceStampedNote { Content = "source" }.Save();
        using (runtime.UsePartition("secondary"))
            await new TwiceStampedNote { Id = source.Id, Content = "target" }.Save();

        var result = await TwiceStampedNote.Mirror(MirrorMode.Bidirectional).To(partition: "secondary").Run();

        result.Conflicts.Should().ContainSingle();
        result.Warnings.Should().Contain(warning => warning.Contains("ambiguous", StringComparison.Ordinal));
        (await TwiceStampedNote.Get(source.Id))!.Content.Should().Be("source");
    }

    /// <summary>
    /// NK-019. A filtered Push mirror tested replica rows against the authoritative side without the predicate, so a
    /// row that left the predicate there stayed in the replica with its last matching copy.
    /// </summary>
    [Theory]
    [InlineData(MirrorMode.Push)]
    [InlineData(MirrorMode.Pull)]
    public async Task Mirror_WithPredicate_RemovesReplicaRowsWhoseAuthoritativeRowLeftThePredicate(MirrorMode mode)
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        // Push: the base set is authoritative and "mirror" the replica. Pull swaps them.
        var authoritative = mode == MirrorMode.Push ? "" : "mirror";
        var replica = mode == MirrorMode.Push ? "mirror" : "";
        TransferTodo todo;
        using (EntityContext.Partition(authoritative))
            todo = await new TransferTodo { Title = "published", Active = true }.Save();

        (await TransferTodo.Mirror(todo => todo.Active, mode).To(partition: "mirror").Run()).CopiedCount.Should().Be(1);

        using (EntityContext.Partition(authoritative))
        {
            todo.Active = false;
            await todo.Save();
        }

        var second = await TransferTodo.Mirror(todo => todo.Active, mode).To(partition: "mirror").Run();

        second.DeletedCount.Should().Be(1);
        using (EntityContext.Partition(replica))
            (await TransferTodo.Get(todo.Id)).Should().BeNull("the authoritative row no longer matches the mirror");
        using (EntityContext.Partition(authoritative))
            (await TransferTodo.Get(todo.Id)).Should().NotBeNull();
    }

    [Fact]
    public async Task To_WithSourceAndAdapter_ShouldThrow()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);

        Action act = () => TransferTodo.Copy().To(source: "primary", adapter: "sqlite");
        act.Should().Throw<InvalidOperationException>();
    }

    /// <summary>
    /// NK-110. A blank axis was turned into "inherit", so inside an ambient partition no endpoint could name the base
    /// set. An empty axis now names its base value, and an axis left out still inherits.
    /// </summary>
    [Fact]
    public async Task Transfer_EmptyPartition_NamesTheBaseSet_AndAnOmittedOneInherits()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        await new TransferTodo { Id = "base", Title = "base", Active = true }.Save();
        using (runtime.UsePartition("hot")) await new TransferTodo { Id = "hot", Title = "hot", Active = true }.Save();

        using (runtime.UsePartition("hot"))
        {
            var fromBase = await TransferTodo.Copy().From(partition: "").To(partition: "archive").Run();
            fromBase.ResolvedFrom!.Container.Should().Be("TransferTodo");
            var inherited = await TransferTodo.Copy().To(partition: "dest").Run();
            inherited.ResolvedFrom!.Container.Should().Be("TransferTodo#hot");
        }

        using (runtime.UsePartition("archive"))
            (await TransferTodo.All()).Select(todo => todo.Id).Should().Equal("base");
        using (runtime.UsePartition("dest"))
            (await TransferTodo.All()).Select(todo => todo.Id).Should().Equal("hot");
    }

    /// <summary>
    /// NK-110. The two routing axes inherited separately, so To(adapter:) inside an ambient source carried both and threw.
    /// Naming one of them names the route: the other is not inherited.
    /// </summary>
    [Fact]
    public async Task Transfer_NamingAnAdapterInsideAnAmbientSource_ReachesThatAdapter()
    {
        var runtime = _hosts.Archive;
        await Reset(runtime);
        runtime.BindHost();

        using (EntityContext.Source("Archive"))
        {
            await new TransferTodo { Id = "archived", Title = "archived", Active = true }.Save();
            var result = await TransferTodo.Copy().To(adapter: TransferAdapterFactory.ProviderId, partition: "dest").Run();
            result.ResolvedFrom!.Source.Should().Be("Archive");
            result.ResolvedTo!.Source.Should().Be("Default");
        }

        using (runtime.UsePartition("dest"))
            (await TransferTodo.Get("archived")).Should().NotBeNull();
    }

    [Fact]
    public async Task Batch_BoundsProviderPagesAndDestinationWrites()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        using (runtime.UsePartition("active"))
            for (var i = 0; i < 5; i++)
                await new TransferTodo { Title = $"bounded-{i}", Active = true }.Save();

        var repository = runtime.Services.GetRequiredService<TransferAdapterFactory>()
            .Repository<TransferTodo>();
        repository.ResetObservations();
        var audits = new List<TransferAuditBatch>();

        var result = await TransferTodo.Copy()
            .From(partition: "active")
            .To(partition: "archive")
            .Batch(2)
            .Audit(audits.Add)
            .Run();

        result.CopiedCount.Should().Be(5);
        repository.MaxRequestedPageSize.Should().Be(2);
        repository.MaxUpsertManyCount.Should().Be(2);
        audits.Where(batch => !batch.IsSummary).Should().OnlyContain(batch => batch.BatchCount <= 2);
        audits.Last().IsSummary.Should().BeTrue();
    }

    /// <summary>
    /// NK-306. Another writer removes a row the Move already copied, behind its read. A numbered source page shifts
    /// down by one, so the next page used to start one row late: the skipped row was never copied and stayed in the
    /// source while the Move reported success. The read continues after the last identity it returned instead.
    /// </summary>
    [Fact]
    public async Task Move_ARowDeletedBehindTheRead_DoesNotMakeTheMoveSkipTheNextRow()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        using (runtime.UsePartition("hot"))
            foreach (var id in new[] { "a1", "a2", "a3" })
                await new TransferTodo { Id = id, Title = id, Active = true }.Save();

        var repository = runtime.Services.GetRequiredService<TransferAdapterFactory>()
            .Repository<TransferTodo>();
        repository.ResetObservations();

        var result = await TransferTodo.Move()
            .From(partition: "hot")
            .To(partition: "archive")
            .Batch(1)
            .Audit(batch =>
            {
                if (batch is { IsSummary: false, BatchNumber: 1 })
                    repository.BeforeNextQuery = () => repository.Delete("a1").GetAwaiter().GetResult();
            })
            .Run();

        result.CopiedCount.Should().Be(3, "every row present for the whole read is copied");
        result.DeletedCount.Should().Be(2, "the row another writer removed is not counted as moved");
        using (runtime.UsePartition("hot"))
            (await TransferTodo.All()).Should().BeEmpty();
        using (runtime.UsePartition("archive"))
            (await TransferTodo.All()).Select(todo => todo.Id).Should().BeEquivalentTo(["a1", "a2", "a3"]);
    }

    /// <summary>
    /// NK-183. A row another writer removed between the Move's check and its delete made the delete return fewer rows
    /// than asked, and the Move threw with earlier batches already deleted and its counts lost. It now reports the
    /// shortfall and finishes the remaining batches.
    /// </summary>
    [Fact]
    public async Task Move_ADeleteThatRemovesFewerRows_IsReportedAndTheRemainingBatchesRun()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        using (runtime.UsePartition("hot"))
            foreach (var id in new[] { "a1", "a2", "a3" })
                await new TransferTodo { Id = id, Title = id, Active = true }.Save();

        var repository = runtime.Services.GetRequiredService<TransferAdapterFactory>()
            .Repository<TransferTodo>();
        repository.ResetObservations();
        repository.BeforeNextDeleteMany = () => repository.Delete("a1").GetAwaiter().GetResult();

        var result = await TransferTodo.Move().From(partition: "hot").To(partition: "archive").Batch(1).Run();

        result.CopiedCount.Should().Be(3);
        result.DeletedCount.Should().Be(2);
        result.Warnings.Should().ContainSingle(warning => warning.Contains("1 moved row(s) were copied but not removed"));
        using (runtime.UsePartition("hot"))
            (await TransferTodo.All()).Should().BeEmpty("the batches after the short one still ran");
    }

    /// <summary>NK-183. The Mirror's replica delete reports a short receipt the same way instead of throwing.</summary>
    [Fact]
    public async Task Mirror_ADeleteThatRemovesFewerRows_IsReported()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        using (runtime.UsePartition("archive"))
            foreach (var id in new[] { "r1", "r2" })
                await new TransferTodo { Id = id, Title = id, Active = true }.Save();

        var repository = runtime.Services.GetRequiredService<TransferAdapterFactory>()
            .Repository<TransferTodo>();
        repository.ResetObservations();
        repository.BeforeNextDeleteMany = () => repository.Delete("r1").GetAwaiter().GetResult();

        var result = await TransferTodo.Mirror().From(partition: "active").To(partition: "archive").Run();

        result.DeletedCount.Should().Be(1);
        result.Warnings.Should().ContainSingle(warning => warning.Contains("1 row(s) the Mirror meant to delete"));
        using (runtime.UsePartition("archive"))
            (await TransferTodo.All()).Should().BeEmpty();
    }

    /// <summary>
    /// NK-205. A row with a lower identity enters the Move's predicate between two source pages. A numbered page
    /// counted it and read a row it had already copied a second time. The row that entered behind the read is not
    /// read at all, so it is neither copied nor deleted, and nothing is read twice.
    /// </summary>
    [Fact]
    public async Task Move_ARowEnteringThePredicateBehindTheRead_IsNotCopiedAndNothingIsReadTwice()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        using (runtime.UsePartition("hot"))
        {
            await new TransferTodo { Id = "a", Title = "a", Active = false }.Save();
            foreach (var id in new[] { "b", "c", "d", "e" })
                await new TransferTodo { Id = id, Title = id, Active = true }.Save();
        }

        var repository = runtime.Services.GetRequiredService<TransferAdapterFactory>()
            .Repository<TransferTodo>();
        repository.ResetObservations();

        var result = await TransferTodo.Move(todo => todo.Active)
            .From(partition: "hot")
            .To(partition: "archive")
            .Batch(2)
            .Audit(batch =>
            {
                if (batch is { IsSummary: false, BatchNumber: 1 })
                    repository.BeforeNextQuery = () => repository
                        .Upsert(new TransferTodo { Id = "a", Title = "a", Active = true }).GetAwaiter().GetResult();
            })
            .Run();

        result.ReadCount.Should().Be(4);
        result.CopiedCount.Should().Be(4);
        result.DeletedCount.Should().Be(4);
        result.Warnings.Should().BeEmpty();
        using (runtime.UsePartition("hot"))
            (await TransferTodo.All()).Select(todo => todo.Id).Should().Equal("a");
        using (runtime.UsePartition("archive"))
            (await TransferTodo.All()).Select(todo => todo.Id).Should().BeEquivalentTo(["b", "c", "d", "e"]);
    }

    /// <summary>NK-254. A transfer counts past Int32: its totals and the audit's running numbers are 64-bit.</summary>
    [Fact]
    public void Transfer_counters_are_64_bit()
    {
        typeof(TransferResult<string>).GetProperties()
            .Where(property => property.Name.EndsWith("Count", StringComparison.Ordinal))
            .Should().OnlyContain(property => property.PropertyType == typeof(long));
        typeof(TransferAuditBatch).GetProperty(nameof(TransferAuditBatch.BatchNumber))!.PropertyType.Should().Be(typeof(long));
        typeof(TransferAuditBatch).GetProperty(nameof(TransferAuditBatch.TotalProcessed))!.PropertyType.Should().Be(typeof(long));
    }

    [Fact]
    public async Task Copy_AmbiguousDestinationFault_IsNotReplayed()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        using (runtime.UsePartition("active"))
            await new TransferTodo { Title = "one-dispatch", Active = true }.Save();

        var repository = runtime.Services.GetRequiredService<TransferAdapterFactory>()
            .Repository<TransferTodo>();
        repository.ResetObservations();
        repository.ThrowAfterNextUpsertMany = true;

        var act = () => TransferTodo.Copy()
            .From(partition: "active")
            .To(partition: "archive")
            .Batch(1)
            .Run();

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("injected ambiguous destination fault");
        repository.UpsertManyCalls.Should().Be(1);
    }

    /// <summary>
    /// DATA-0113. This spec previously asserted that a transfer over an adapter without provider-bounded
    /// paging throws <c>QueryStreamRejectedException</c>. That contradicted the real-adapter conformance
    /// kit — which asserts transfers work and had been red for InMemory, JSON, and Redis ever since — and
    /// it left <c>Copy</c>/<c>Move</c> broken on JSON, the Data pillar's own floor adapter. The transfer
    /// DSL now reads with the strongest strategy the provider supports, and says which one it used.
    /// </summary>
    [Fact]
    public async Task Copy_MissingBoundedPaging_MaterializesTheSourceAndReportsIt()
    {
        await using var runtime = await CreateRuntime(unboundedTodos: true);
        var repository = runtime.Services.GetRequiredService<TransferAdapterFactory>().Repository<TransferTodo>();
        await Reset(runtime);
        runtime.BindHost();

        using (runtime.UsePartition("active"))
            for (var i = 0; i < 3; i++)
                await new TransferTodo { Title = $"unbounded-{i}", Active = true }.Save();

        repository.ResetObservations();

        var result = await TransferTodo.Copy()
            .From(partition: "active")
            .To(partition: "archive")
            .Batch(2)
            .Run();

        result.CopiedCount.Should().Be(3, "an unqualified provider must not silently drop the transfer");
        result.Warnings.Should().Contain(
            warning => warning.Contains("provider-bounded paging"),
            "materializing instead of streaming is reported, never silent");

        // Writes stay batched even when the read could not be: 3 rows at Batch(2) is two dispatches.
        repository.UpsertManyCalls.Should().Be(2);
    }

    /// <summary>
    /// NK-251. A builder kept its warnings on itself, so a second Run reported what the first one saw: the materialized
    /// read notice came back on a run that streamed. Each Run reports its own warnings.
    /// </summary>
    [Fact]
    public async Task Run_TwiceOnOneBuilder_ReportsEachRunsOwnWarnings()
    {
        await using var runtime = await CreateRuntime(settings: Archive, unboundedTodos: true);
        await Reset(runtime);
        runtime.BindHost();

        using (runtime.UsePartition("active"))
            await new TransferTodo { Title = "reused", Active = true }.Save();
        using (EntityContext.Source("Archive"))
        using (runtime.UsePartition("active"))
            await new TransferTodo { Title = "reused", Active = true }.Save();

        var builder = TransferTodo.Copy().From(partition: "active").To(partition: "archive");

        (await builder.Run()).Warnings.Should().ContainSingle(warning => warning.Contains("provider-bounded paging"));

        builder.From(source: "Archive", partition: "active");
        (await builder.Run()).Warnings.Should().BeEmpty("the second run streamed and saw nothing to warn about");
    }

    [Fact]
    public async Task Copy_CancellationBeforeCandidatePage_PreventsDestinationDispatch()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        var repository = runtime.Services.GetRequiredService<TransferAdapterFactory>()
            .Repository<TransferTodo>();
        repository.ResetObservations();
        using var cancellation = new CancellationTokenSource();
        repository.BeforeNextQuery = cancellation.Cancel;

        var act = () => TransferTodo.Copy()
            .To(partition: "archive")
            .Batch(2)
            .Run(cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        repository.QueryCalls.Should().Be(1);
        repository.UpsertManyCalls.Should().Be(0);
    }

    /// <summary>
    /// A store that does not take the page it is asked for returns its candidates whole; the framework takes each
    /// batch (adapter convergence phase 5, S1). The legacy branch refused this store; the surviving loop serves it.
    /// </summary>
    [Fact]
    public async Task Copy_StoreThatDoesNotPage_IsPagedByTheFramework()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        using (runtime.UsePartition("active"))
            for (var i = 0; i < 3; i++)
                await new TransferTodo { Title = $"unpaged-{i}", Active = true }.Save();

        var repository = runtime.Services.GetRequiredService<TransferAdapterFactory>()
            .Repository<TransferTodo>();
        repository.ResetObservations();
        repository.HandlePagination = false;

        var result = await TransferTodo.Copy()
            .From(partition: "active")
            .To(partition: "archive")
            .Batch(2)
            .Run();

        result.CopiedCount.Should().Be(3);
        repository.UpsertManyCalls.Should().Be(2, "writes stay batched: 3 rows at Batch(2)");
    }

    [Fact]
    public async Task Copy_SameContext_IsNoOpBeforeProviderWork()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        var repository = runtime.Services.GetRequiredService<TransferAdapterFactory>()
            .Repository<TransferTodo>();
        repository.ResetObservations();

        var result = await TransferTodo.Copy()
            .From(partition: "active")
            .To(partition: "active")
            .Run();

        result.CopiedCount.Should().Be(0);
        result.Warnings.Should().ContainSingle(warning => warning.Contains("was skipped", StringComparison.Ordinal));
        repository.QueryCalls.Should().Be(0);
        repository.UpsertManyCalls.Should().Be(0);
    }

    /// <summary>
    /// NK-006 / NK-048 (DATA-0125). An unset To() axis inherits the ambient partition, so this Move is written as
    /// two endpoints and resolves to one container. It used to copy the rows onto themselves and delete them.
    /// </summary>
    [Fact]
    public async Task Move_DestinationInheritingTheAmbientPartition_IsRefusedBeforeProviderWork()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        var repository = runtime.Services.GetRequiredService<TransferAdapterFactory>()
            .Repository<TransferTodo>();
        using (runtime.UsePartition("hot"))
        {
            for (var i = 0; i < 3; i++)
                await new TransferTodo { Title = $"ambient-{i}", Active = true }.Save();
            repository.ResetObservations();

            var refusal = await Record.ExceptionAsync(() => TransferTodo.Move().From(partition: "hot").To().Run());
            var (queries, upserts) = (repository.QueryCalls, repository.UpsertManyCalls);

            (await TransferTodo.All()).Should().HaveCount(3, "a Move onto its own container must not delete anything");
            refusal.Should().BeOfType<InvalidOperationException>()
                .Which.Message.Should().Contain("would delete every row it copied").And.Contain("TransferTodo#hot");
            queries.Should().Be(0);
            upserts.Should().Be(0);
        }
    }

    [Fact]
    public async Task MoveAndMirror_SameDeclaredContext_AreRefused()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        using (runtime.UsePartition("active"))
            await new TransferTodo { Title = "kept", Active = true }.Save();

        await FluentActions.Invoking(() => TransferTodo.Move().From(partition: "active").To(partition: "active").Run())
            .Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Invoking(() => TransferTodo.Mirror(MirrorMode.Bidirectional)
                .From(partition: "active").To(partition: "active").Run())
            .Should().ThrowAsync<InvalidOperationException>();

        using (runtime.UsePartition("active"))
            (await TransferTodo.All()).Should().ContainSingle(todo => todo.Title == "kept");
    }

    [Fact]
    public async Task Mirror_Push_RemovesReplicaOnlyIdentitiesAfterBoundedRead()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        TransferTodo current;
        using (runtime.UsePartition("active"))
            current = await new TransferTodo { Title = "current", Active = true }.Save();
        using (runtime.UsePartition("archive"))
        {
            await new TransferTodo { Id = current.Id, Title = "old", Active = true }.Save();
            await new TransferTodo { Title = "replica-only", Active = true }.Save();
        }

        var result = await TransferTodo.Mirror()
            .From(partition: "active")
            .To(partition: "archive")
            .Batch(1)
            .Run();

        result.CopiedCount.Should().Be(1);
        result.DeletedCount.Should().Be(1);
        using (runtime.UsePartition("archive"))
            (await TransferTodo.All()).Should().ContainSingle(todo => todo.Id == current.Id && todo.Title == "current");
    }

    /// <summary>
    /// NK-050 (DATA-0149). A transfer used to write every row as a Save, so a Copy marked every row fresh and an archiving
    /// Move replaced every last-modified value with the move time. By default it now carries the stored values.
    /// </summary>
    [Theory]
    [InlineData(TransferKind.Copy)]
    [InlineData(TransferKind.Move)]
    [InlineData(TransferKind.Mirror)]
    public async Task Transfer_KeepsStoredTimestampsByDefault(TransferKind kind)
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        var created = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
        AuditedNote stored;
        using (runtime.UsePartition("hot"))
            stored = await new AuditedNote { Content = "kept", CreatedAt = created }.Save();
        await Task.Delay(30);

        var result = kind switch
        {
            TransferKind.Copy => await AuditedNote.Copy().From(partition: "hot").To(partition: "archive").Run(),
            TransferKind.Move => await AuditedNote.Move().From(partition: "hot").To(partition: "archive").Run(),
            _ => await AuditedNote.Mirror().From(partition: "hot").To(partition: "archive").Run()
        };

        result.CopiedCount.Should().Be(1);
        using (runtime.UsePartition("archive"))
        {
            var archived = (await AuditedNote.Get(stored.Id))!;
            archived.UpdatedAt.Should().Be(stored.UpdatedAt, "an exact transfer keeps the OnSave timestamp it read");
            archived.CreatedAt.Should().Be(created);
        }
    }

    /// <summary>
    /// NK-050 (DATA-0149). Load, Upsert and Remove lifecycle and registered write stamps no longer run for a transfer's
    /// own reads and writes, so an AfterLoad that mutates its entity is not persisted to the destination, a validator
    /// cannot cancel a Move partway, and a Move fires no Remove hook per moved row.
    /// </summary>
    [Theory]
    [InlineData(TransferKind.Copy)]
    [InlineData(TransferKind.Move)]
    [InlineData(TransferKind.Mirror)]
    public async Task Transfer_RunsNoLifecycleOrWriteStampsByDefault(TransferKind kind)
    {
        var runtime = _hosts.Hooked;
        await Reset(runtime);
        runtime.BindHost();

        HookedNote seeded;
        using (runtime.UsePartition("hot"))
            seeded = await new HookedNote { Content = "stored" }.Save();
        HookedNote.Counts.Clear();

        var result = kind switch
        {
            TransferKind.Copy => await HookedNote.Copy().From(partition: "hot").To(partition: "archive").Run(),
            TransferKind.Move => await HookedNote.Move().From(partition: "hot").To(partition: "archive").Run(),
            _ => await HookedNote.Mirror().From(partition: "hot").To(partition: "archive").Run()
        };

        result.CopiedCount.Should().Be(1);
        result.DeletedCount.Should().Be(kind == TransferKind.Move ? 1 : 0);
        HookedNote.Counts.Should().BeEmpty("no Lifecycle or write stamp runs for an exact transfer");
        var repository = runtime.Services.GetRequiredService<TransferAdapterFactory>().Repository<HookedNote>();
        repository.Peek("archive", seeded.Id)!.Content.Should().Be("stored", "the AfterLoad mutation is not persisted");
    }

    /// <summary>NK-050 (DATA-0149). Save semantics remain available as an explicit choice.</summary>
    [Fact]
    public async Task Transfer_WithSemanticFidelity_WritesEachRowAsASave()
    {
        var runtime = _hosts.Hooked;
        await Reset(runtime);
        runtime.BindHost();

        HookedNote seeded;
        using (runtime.UsePartition("hot"))
            seeded = await new HookedNote { Content = "stored" }.Save();
        HookedNote.Counts.Clear();
        await Task.Delay(30);

        var result = await HookedNote.Move()
            .From(partition: "hot")
            .To(partition: "archive")
            .Fidelity(TransferFidelity.Semantic)
            .Run();

        result.CopiedCount.Should().Be(1);
        HookedNote.Counts.Should().ContainKeys("load", "upsert", "remove", "stamp");
        var repository = runtime.Services.GetRequiredService<TransferAdapterFactory>().Repository<HookedNote>();
        var archived = repository.Peek("archive", seeded.Id)!;
        archived.Content.Should().Be("stored|loaded", "a Semantic transfer persists what Load lifecycle produced");
        archived.UpdatedAt.Should().BeAfter(seeded.UpdatedAt, "a Semantic write stamps OnSave with the transfer time");
    }

    /// <summary>
    /// The audit callback is application code: work it does runs as ordinary Entity work, not as part of the transfer.
    /// </summary>
    [Fact]
    public async Task Transfer_AuditCallbackRunsAsOrdinaryEntityWork()
    {
        var runtime = _hosts.Hooked;
        await Reset(runtime);
        runtime.BindHost();

        using (runtime.UsePartition("hot"))
            await new HookedNote { Content = "stored" }.Save();
        HookedNote.Counts.Clear();

        await HookedNote.Copy()
            .From(partition: "hot")
            .To(partition: "archive")
            .Audit(batch =>
            {
                if (!batch.IsSummary) new HookedNote { Content = "audit" }.Save().GetAwaiter().GetResult();
            })
            .Run();

        HookedNote.Counts.Should().ContainKeys("upsert", "stamp");
    }

    /// <summary>
    /// NK-109. A bidirectional mirror restamped the winner's OnSave timestamp on the losing side, so every run found the
    /// other side newer, rewrote it, and Latest compared mirror times instead of edit times. An exact mirror writes the
    /// winner's own timestamp: the second run finds both sides equal and writes nothing, and a later edit still wins.
    /// </summary>
    [Fact]
    public async Task Mirror_Bidirectional_ConvergesAndKeepsTheWinnersTimestamp()
    {
        var runtime = _hosts.Default;
        await Reset(runtime);
        runtime.BindHost();

        var source = await new AuditedNote { Content = "v2" }.Save();
        await Task.Delay(30);
        AuditedNote target;
        using (runtime.UsePartition("secondary"))
            target = await new AuditedNote { Id = source.Id, Content = "v2" }.Save();

        Task<TransferResult> Mirror()
            => AuditedNote.Mirror(MirrorMode.Bidirectional).To(partition: "secondary").Run();

        (await Mirror()).CopiedCount.Should().Be(1, "the newer target row is written back to the source");
        (await AuditedNote.Get(source.Id))!.UpdatedAt.Should().Be(target.UpdatedAt);
        (await Mirror()).CopiedCount.Should().Be(0, "both sides now hold the same edit time");
        (await Mirror()).CopiedCount.Should().Be(0);

        await Task.Delay(30);
        var edited = await new AuditedNote { Id = source.Id, Content = "v3" }.Save();
        (await Mirror()).CopiedCount.Should().Be(1, "an edit made after the mirror is newer than the mirrored copy");
        using (runtime.UsePartition("secondary"))
        {
            var mirrored = (await AuditedNote.Get(source.Id))!;
            mirrored.Content.Should().Be("v3");
            mirrored.UpdatedAt.Should().Be(edited.UpdatedAt);
        }
        (await Mirror()).CopiedCount.Should().Be(0);
    }

    /// <summary>
    /// NK-250. A transfer learned that a side it writes is read-only only at its first write there: a Move from a
    /// read-only source copied the whole selection and then failed at the first delete. Every side a transfer writes is
    /// checked before the first read.
    /// </summary>
    [Fact]
    public async Task Transfer_ThatWritesAReadOnlySource_IsRefusedBeforeItReadsOrWrites()
    {
        await using var runtime = await CreateRuntime(settings: ReadOnlyLegacy);
        await Reset(runtime);
        runtime.BindHost();

        var factory = runtime.Services.GetRequiredService<TransferAdapterFactory>();
        var legacy = factory.Repository<TransferTodo>("Legacy");
        await legacy.Upsert(new TransferTodo { Id = "legacy-1", Title = "legacy", Active = true });
        await new TransferTodo { Id = "local-1", Title = "local", Active = true }.Save();
        legacy.ResetObservations();
        var local = factory.Repository<TransferTodo>();
        local.ResetObservations();

        var move = await Record.ExceptionAsync(() => TransferTodo.Move().From(source: "Legacy").To(partition: "archive").Run());
        move.Should().BeOfType<DataSourcePolicyException>();
        var copy = await Record.ExceptionAsync(() => TransferTodo.Copy().To(source: "Legacy", partition: "archive").Run());
        copy.Should().BeOfType<DataSourcePolicyException>();

        legacy.QueryCalls.Should().Be(0, "the Move is refused before it reads its read-only origin");
        local.QueryCalls.Should().Be(0, "the Copy is refused before it reads its origin");
        local.UpsertManyCalls.Should().Be(0);
        using (runtime.UsePartition("archive"))
            (await TransferTodo.All()).Should().BeEmpty();
    }

    /// <summary>
    /// NK-253. Admission counted the side a transfer only reads as a mutation, so a Copy out of the default failed while a
    /// cutover had closed the default's writes, and held the drain open while it ran. The side read is admitted as a read.
    /// </summary>
    [Fact]
    public async Task Copy_FromARouteWhoseWritesAreClosed_RunsAndMoveIsRefused()
    {
        var runtime = _hosts.Archive;
        await Reset(runtime);
        runtime.BindHost();

        await new TransferTodo { Id = "kept", Title = "kept", Active = true }.Save();
        var route = ((EntityInterceptorPipeline<TransferTodo, string>)runtime.Services.GetRequiredService<IDataService>()
            .GetRepository<TransferTodo, string>()).RouteBinding!;
        var horizon = runtime.Services.GetRequiredService<DataOperationHorizon>();

        await using (await horizon.CloseAndDrain(
                         [new DataRouteMaintenanceRequest(route, BlockReads: false, BlockWrites: true)],
                         CancellationToken.None))
        {
            var copied = await TransferTodo.Copy().To(source: "Archive", partition: "archive").Run();
            copied.CopiedCount.Should().Be(1, "a Copy only reads the default");

            var move = await Record.ExceptionAsync(() => TransferTodo.Move().To(source: "Archive", partition: "cold").Run());
            move.Should().BeOfType<DataSwitchInProgressException>("a Move deletes from the default");
        }

        (await TransferTodo.Get("kept")).Should().NotBeNull();
    }

    private static readonly IReadOnlyDictionary<string, string?> ReadOnlyLegacy = new Dictionary<string, string?>
    {
        ["Koan:Data:Sources:Legacy:Adapter"] = TransferAdapterFactory.ProviderId,
        ["Koan:Data:Sources:Legacy:ConnectionString"] = "legacy",
        ["Koan:Data:Sources:Legacy:Access"] = "ReadOnly"
    };

    private static readonly IReadOnlyDictionary<string, string?> Archive = new Dictionary<string, string?>
    {
        ["Koan:Data:Sources:Archive:Adapter"] = TransferAdapterFactory.ProviderId,
        ["Koan:Data:Sources:Archive:ConnectionString"] = "archive"
    };

    private static Task<DataCoreRuntimeFixture> CreateRuntime(
        Action? compose = null,
        IReadOnlyDictionary<string, string?>? settings = null,
        bool unboundedTodos = false)
        => DataCoreRuntimeFixture.Create(extraSettings: settings, configureServices: services =>
        {
            compose?.Invoke();
            services.AddSingleton(new TransferAdapterFactory(unboundedTodos));
            services.AddSingleton<IDataStoreFactory>(provider =>
                provider.GetRequiredService<TransferAdapterFactory>());
        });

    /// <summary>Empties every store of the host's fake adapter and clears its knobs: the rows go, the host stays.</summary>
    private static ValueTask Reset(DataCoreRuntimeFixture runtime)
    {
        runtime.Services.GetRequiredService<TransferAdapterFactory>().Reset();
        HookedNote.Counts.Clear();
        runtime.BindHost();
        return ValueTask.CompletedTask;
    }

    /// <summary>The hosts this spec shares, one per shape its tests use more than once.</summary>
    public sealed class TransferHosts : IAsyncLifetime
    {
        internal DataCoreRuntimeFixture Default { get; private set; } = null!;
        internal DataCoreRuntimeFixture Hooked { get; private set; } = null!;
        internal DataCoreRuntimeFixture Archive { get; private set; } = null!;

        public async ValueTask InitializeAsync()
        {
            var hosts = await Task.WhenAll(
                CreateRuntime(),
                CreateRuntime(HookedNote.Register),
                CreateRuntime(settings: EntityTransferDslSpec.Archive));
            (Default, Hooked, Archive) = (hosts[0], hosts[1], hosts[2]);
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var host in new[] { Default, Hooked, Archive })
                if (host is not null) await host.DisposeAsync();
        }
    }

    [DataAdapter(TransferAdapterFactory.ProviderId)]
    private sealed class TransferTodo : Entity
    {
        public string Title { get; set; } = "";
        public bool Active { get; set; }

        [Timestamp(OnSave = true)]
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }

    [DataAdapter(TransferAdapterFactory.ProviderId)]
    private sealed class BasicNote : Entity
    {
        public string Content { get; set; } = "";
    }

    [DataAdapter(TransferAdapterFactory.ProviderId)]
    private sealed class MirrorFlag : Entity
    {
        public bool Enabled { get; set; } = true;
        public string Owner { get; private set; } = "unassigned";
        public Dictionary<string, string> Meta { get; set; } = new();
        public List<string> Tags { get; set; } = ["seeded"];

        // Set once and given explicitly, so Latest deterministically picks the target.
        [Timestamp]
        public DateTime UpdatedAt { get; set; }

        public void AssignOwner(string owner) => Owner = owner;
    }

    [DataAdapter(TransferAdapterFactory.ProviderId)]
    private sealed class AuditedNote : Entity
    {
        public string Content { get; set; } = "";

        // Declared first on purpose: a set-once creation stamp that copies share.
        [Timestamp]
        public DateTimeOffset CreatedAt { get; set; }

        [Timestamp(OnSave = true)]
        public DateTimeOffset UpdatedAt { get; set; }
    }

    [DataAdapter(TransferAdapterFactory.ProviderId)]
    private sealed class TwiceStampedNote : Entity
    {
        public string Content { get; set; } = "";

        [Timestamp(OnSave = true)]
        public DateTimeOffset ModifiedAt { get; set; }

        [Timestamp(OnSave = true)]
        public DateTimeOffset TouchedAt { get; set; }
    }

    /// <summary>Counts every Lifecycle hook and write stamp that runs for it, and marks what Load produced.</summary>
    [DataAdapter(TransferAdapterFactory.ProviderId)]
    private sealed class HookedNote : Entity
    {
        public static ConcurrentDictionary<string, int> Counts { get; } = new(StringComparer.Ordinal);

        public string Content { get; set; } = "";

        [Timestamp(OnSave = true)]
        public DateTimeOffset UpdatedAt { get; set; }

        public static void Register()
        {
            HookedNote.Lifecycle.AfterLoad(context =>
            {
                Tally("load");
                context.Current.Content += "|loaded";
            });
            HookedNote.Lifecycle.BeforeUpsert(context => { Tally("upsert"); return context.Proceed(); });
            HookedNote.Lifecycle.BeforeRemove(context => { Tally("remove"); return context.Proceed(); });
            StorageWriteContributorRegistry.Register(new WriteStampContributor(
                "transfer-spec-counting-stamp",
                type => type == typeof(HookedNote) ? new CountingStamp() : null));
        }

        private static void Tally(string hook) => Counts.AddOrUpdate(hook, 1, static (_, count) => count + 1);

        private sealed class CountingStamp : IWriteStamp
        {
            public int Priority => 200;
            public void Apply(object entity) => Tally("stamp");
        }
    }

    private sealed class TransferAdapterFactory(bool unboundedTodos = false) : IDataStoreFactory
    {
        public const string ProviderId = "transfer-spec";
        private readonly ConcurrentDictionary<(Type Entity, string Source), object> _stores = new();

        public string Provider => ProviderId;

        public StoreProfile Profile { get; } = new(memoryResident: true);

        /// <summary>The store one source binding opens for an Entity type; the test steers it through its knobs.</summary>
        public TransferStore<TEntity> Repository<TEntity>(string source = "Default")
            where TEntity : class, IEntity<string>
            => (TransferStore<TEntity>)Store(typeof(TEntity), source);

        /// <summary>Every store this factory opened loses its rows and its knobs.</summary>
        public void Reset()
        {
            foreach (var store in _stores.Values.Cast<IResettableStore>())
                store.Reset();
        }

        private object Store(Type entity, string source)
            => _stores.GetOrAdd((entity, source), key =>
            {
                var store = (IResettableStore)Activator.CreateInstance(typeof(TransferStore<>).MakeGenericType(key.Entity))!;
                // What a store declares is fixed for the host's life: a host whose default todo store has no bounded
                // paging is its own shape.
                store.AdvertiseBoundedPaging = !(unboundedTodos && key.Entity == typeof(TransferTodo) && key.Source == "Default");
                return store;
            });

        public IDataStore<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider services, IDataStoreBinding binding)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
        {
            if (typeof(TKey) != typeof(string) ||
                (typeof(TEntity) != typeof(TransferTodo) && typeof(TEntity) != typeof(BasicNote) &&
                 typeof(TEntity) != typeof(MirrorFlag) && typeof(TEntity) != typeof(AuditedNote) &&
                 typeof(TEntity) != typeof(TwiceStampedNote) && typeof(TEntity) != typeof(HookedNote)))
                throw new InvalidOperationException($"The transfer spec store cannot hold {typeof(TEntity).Name}<{typeof(TKey).Name}>.");

            return (IDataStore<TEntity, TKey>)Store(typeof(TEntity), binding.Source);
        }

        // Each source is its own set of containers, so two source names are two stores.
        public ValueTask<bool> ProveDistinctStores(
            IServiceProvider services,
            string source,
            string other,
            CancellationToken ct = default)
            => ValueTask.FromResult(!string.Equals(source, other, StringComparison.OrdinalIgnoreCase));

        public StorageNamingCapability GetNamingCapability(IServiceProvider services)
            => new()
            {
                Style = StorageNamingStyle.EntityType,
                PartitionSeparator = '#',
                Partition = PartitionTokenPolicy.Default
            };
    }

    /// <summary>
    /// A store over containers of JSON snapshots. Its knobs describe a store: it declares it judges every order's window
    /// when <see cref="AdvertiseBoundedPaging"/> and <see cref="HandlePagination"/> (whether it takes the page it is asked
    /// for) both hold, and judges none otherwise, so a store that cannot page is sent no window and returns its
    /// candidates whole. The hooks run inside the next store call, against that call's container.
    /// </summary>
    private interface IResettableStore
    {
        bool AdvertiseBoundedPaging { get; set; }
        void Reset();
    }

    private sealed class TransferStore<TEntity> :
        IResettableStore,
        IDataStore<TEntity, string>,
        IStoreQuery<TEntity, string>,
        IBulkWrite<TEntity, string>,
        IBulkRemove<string>
        where TEntity : class, IEntity<string>
    {
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, string>> _containers =
            new(StringComparer.Ordinal);
        private string _current = "";

        public bool AdvertiseBoundedPaging { get; set; } = true;
        public bool HandlePagination { get; set; } = true;
        public bool ThrowAfterNextUpsertMany { get; set; }
        public Action? BeforeNextQuery { get; set; }
        public Action? BeforeNextDeleteMany { get; set; }
        public int QueryCalls { get; private set; }
        public int UpsertManyCalls { get; private set; }
        public int MaxRequestedPageSize { get; private set; }
        public int MaxUpsertManyCount { get; private set; }
        public List<string> Calls { get; } = [];

        public void Reset()
        {
            _containers.Clear();
            _current = "";
            ResetObservations();
        }

        public void ResetObservations()
        {
            HandlePagination = true;
            ThrowAfterNextUpsertMany = false;
            BeforeNextQuery = null;
            BeforeNextDeleteMany = null;
            QueryCalls = 0;
            UpsertManyCalls = 0;
            MaxRequestedPageSize = 0;
            MaxUpsertManyCount = 0;
            Calls.Clear();
        }

        public FilterSupport FilterSupport => FilterSupport.Full;
        public FilterExecutionProfile FilterExecution { get; } = new(FilterExecutionKind.Native, SupportsBoundedCandidates: true);
        public WindowSupport Window => new(_ => AdvertiseBoundedPaging && HandlePagination, NullPlacement.Low);
        public int? MaxItems => null;

        /// <summary>The row as stored in a partition's container, without the pipeline's load lifecycle.</summary>
        public TEntity? Peek(string partition, string id)
            => _containers.FirstOrDefault(pair => Partition(pair.Key) == partition).Value is { } set &&
               set.TryGetValue(id, out var json)
                ? Materialize(json)
                : null;

        /// <summary>Another writer, acting on the container of the store call in progress.</summary>
        public Task<bool> Delete(string id) => Task.FromResult(Set(_current).TryRemove(id, out _));

        /// <summary>Another writer, acting on the container of the store call in progress.</summary>
        public Task Upsert(TEntity model)
        {
            Set(_current)[model.Id] = Snapshot(model);
            return Task.CompletedTask;
        }

        public Task<StoredRecord<TEntity>?> Read(RecordKey<string> key, ContainerName container, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(Set(container.Value).TryGetValue(key.Identity, out var json)
                ? new StoredRecord<TEntity>(Materialize(json))
                : null);
        }

        public Task Write(RecordKey<string> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Set(container.Value)[key.Identity] = Snapshot(record.Entity);
            return Task.CompletedTask;
        }

        public Task WriteMany(
            IReadOnlyList<(RecordKey<string> Key, StoredRecord<TEntity> Record)> records,
            ContainerName container,
            CancellationToken ct)
        {
            UpsertManyCalls++;
            Calls.Add($"upsert:{Partition(container)}");
            var set = Set(container.Value);
            foreach (var (key, record) in records)
            {
                ct.ThrowIfCancellationRequested();
                set[key.Identity] = Snapshot(record.Entity);
            }
            MaxUpsertManyCount = Math.Max(MaxUpsertManyCount, records.Count);
            if (ThrowAfterNextUpsertMany)
            {
                ThrowAfterNextUpsertMany = false;
                throw new InvalidOperationException("injected ambiguous destination fault");
            }
            return Task.CompletedTask;
        }

        public Task<bool> Remove(RecordKey<string> key, ContainerName container, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(Set(container.Value).TryRemove(key.Identity, out _));
        }

        public Task<int> RemoveMany(IReadOnlyList<RecordKey<string>> keys, ContainerName container, CancellationToken ct)
        {
            _current = container.Value;
            var before = BeforeNextDeleteMany;
            BeforeNextDeleteMany = null;
            before?.Invoke();
            Calls.Add($"delete:{Partition(container)}");
            var set = Set(container.Value);
            var count = 0;
            foreach (var key in keys)
            {
                ct.ThrowIfCancellationRequested();
                if (set.TryRemove(key.Identity, out _)) count++;
            }
            return Task.FromResult(count);
        }

        public async IAsyncEnumerable<StoredRecord<TEntity>> Scan(
            ScanRequest request,
            ContainerName container,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            foreach (var json in Set(container.Value).Values.ToArray())
            {
                ct.ThrowIfCancellationRequested();
                yield return new StoredRecord<TEntity>(Materialize(json));
            }
        }

        public Task<long?> Clear(ContainerName container, CancellationToken ct)
        {
            var set = Set(container.Value);
            long count = set.Count;
            set.Clear();
            return Task.FromResult<long?>(count);
        }

        public Task<RepositoryQueryResult<TEntity>> Query(QueryDefinition query, ContainerName container, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            _current = container.Value;
            QueryCalls++;
            MaxRequestedPageSize = Math.Max(MaxRequestedPageSize, query.HasPagination ? query.EffectivePageSize() : 0);
            var before = BeforeNextQuery;
            BeforeNextQuery = null;
            before?.Invoke();
            ct.ThrowIfCancellationRequested();

            IEnumerable<TEntity> selected = Set(container.Value).Values.Select(Materialize);
            if (query.Filter is not null)
                selected = selected.Where(InMemoryFilterEvaluator.Compile<TEntity>(query.Filter));
            long? total = query.CountStrategy is null ? null : selected.Count();
            if (query.Seek is not null)
                selected = selected.Where(InMemoryFilterEvaluator.Compile<TEntity>(query.SeekFilter()!));
            var ordered = Koan.Data.Core.Sorting.InMemorySorter.Apply(selected.ToArray(), query.Sort);
            var pages = query.HasPagination;
            IReadOnlyList<TEntity> page = pages
                ? ordered.Skip(query.EffectiveOffset()).Take(query.EffectivePageSize()).ToArray()
                : ordered;

            return Task.FromResult(new RepositoryQueryResult<TEntity>
            {
                Items = page,
                FilterHandled = query.Filter is not null,
                TotalCount = total,
                CountExecution = total is null ? CountExecutionKind.None : CountExecutionKind.Exact,
                WindowApplied = query.HasWindow
            });
        }

        public Task<CountResult> Count(QueryDefinition query, ContainerName container, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            IEnumerable<TEntity> selected = Set(container.Value).Values.Select(Materialize);
            if (query.Filter is not null)
                selected = selected.Where(InMemoryFilterEvaluator.Compile<TEntity>(query.Filter));
            return Task.FromResult(CountResult.Exact(selected.LongCount()));
        }

        private ConcurrentDictionary<string, string> Set(string container)
            => _containers.GetOrAdd(container, static _ => new(StringComparer.Ordinal));

        private static string Partition(ContainerName container) => Partition(container.Value);

        private static string Partition(string container)
        {
            var separator = container.IndexOf('#');
            return separator < 0 ? "" : container[(separator + 1)..];
        }

        // A store keeps its own copy and hands out new instances, as every real store does.
        private static string Snapshot(TEntity model)
            => Koan.Data.Core.Polymorphism.EntityJsonSerialization.SerializeDocument(model);

        private static TEntity Materialize(string json)
            => (TEntity)Koan.Data.Core.Polymorphism.EntityJsonSerialization.DeserializeDocument(json, typeof(TEntity))!;
    }
}
