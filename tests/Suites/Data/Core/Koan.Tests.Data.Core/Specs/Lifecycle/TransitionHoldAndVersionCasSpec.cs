using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Model;
using Koan.Tests.Data.Core.Support;
using DataConstants = Koan.Data.Core.Infrastructure.Constants;

namespace Koan.Tests.Data.Core.Specs.Lifecycle;

public sealed class TransitionHoldAndVersionCasSpec
{
    private enum OrderStage { Draft, Approved }

    [DataAdapter("sqlite")]
    private sealed class HoldOrder : Entity<string>
    {
        [Identifier]
        public override string Id { get; set; } = default!;
        public OrderStage Stage { get; set; }
        public string? Notes { get; set; }
    }

    [DataAdapter("inmemory")]
    private sealed class VersionedOrder : Entity<string>
    {
        [Identifier]
        public override string Id { get; set; } = default!;
        public OrderStage Stage { get; set; }
        public string? Notes { get; set; }
        [Version]
        public long Version { get; set; }
    }

    [Fact]
    public async Task Concurrent_sqlite_hold_transitions_on_stale_instances_admit_one_winner_and_never_overwrite()
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(
            includeSqlite: true,
            configureServices: _ => HoldOrder.Lifecycle.States(o => o.Stage, sm => sm
                .Initial(OrderStage.Draft)
                .On("approve", OrderStage.Draft, OrderStage.Approved)));

        var seeded = await new HoldOrder { Id = "h-1", Notes = "seed" }.Save();
        var contenders = new[]
        {
            (await HoldOrder.Get(seeded.Id))!,
            (await HoldOrder.Get(seeded.Id))!,
        };

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = contenders.Select((c, i) => Task.Run(async () =>
        {
            await start.Task;
            try { await c.Transition("approve", o => o.Notes = $"writer-{i}"); return (Refusal?)null; }
            catch (Refusal refusal) { return refusal; }
        })).ToArray();
        start.SetResult();
        var outcomes = await Task.WhenAll(tasks);

        outcomes.Count(static r => r is null).Should().Be(1);
        var refusal = outcomes.Single(static r => r is not null)!;
        refusal.Reason.Kind.Should().Be(ReasonKind.Conflict);
        refusal.Reason.Word.Should().Be(DataConstants.Lifecycle.Transition);

        var winner = Array.FindIndex(outcomes, static r => r is null);
        var stored = (await HoldOrder.Get(seeded.Id))!;
        stored.Stage.Should().Be(OrderStage.Approved);
        stored.Notes.Should().Be($"writer-{winner}");
        contenders[winner].Notes.Should().Be(stored.Notes);
        contenders[1 - winner].Stage.Should().Be(OrderStage.Draft);
        contenders[1 - winner].Notes.Should().Be("seed");
    }

    [Fact]
    public async Task InMemory_versioned_transitions_advance_version_and_reject_stale_version_edits()
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(
            configureServices: _ => VersionedOrder.Lifecycle.States(o => o.Stage, sm => sm
                .Initial(OrderStage.Draft)
                .On("approve", OrderStage.Draft, OrderStage.Approved)));
        using var partition = runtime.UsePartition();

        var inst = await new VersionedOrder { Id = "v-inst", Notes = "seed" }.Save();
        inst.Version.Should().Be(1);
        await inst.Transition("approve");
        inst.Version.Should().Be(2);
        inst.Stage.Should().Be(OrderStage.Approved);
        (await VersionedOrder.Get(inst.Id))!.Version.Should().Be(2);

        var byIdSeed = await new VersionedOrder { Id = "v-byid", Notes = "seed" }.Save();
        byIdSeed.Version.Should().Be(1);
        var byIdOut = await VersionedOrder.Transition(byIdSeed.Id, "approve");
        byIdOut.Version.Should().Be(2);
        byIdOut.Stage.Should().Be(OrderStage.Approved);
        (await VersionedOrder.Get(byIdSeed.Id))!.Version.Should().Be(2);

        var current = await new VersionedOrder { Id = "v-race", Notes = "seed" }.Save();
        var stale = (await VersionedOrder.Get(current.Id))!;
        current.Notes = "edited";
        await current.Save();
        current.Version.Should().Be(2);

        var staleAct = () => stale.Transition("approve");
        var conflict = (await staleAct.Should().ThrowAsync<Refusal>()).Which;
        conflict.Reason.Kind.Should().Be(ReasonKind.Conflict);
        conflict.Reason.Word.Should().Be("concurrency");
        stale.Version.Should().Be(1);
        stale.Stage.Should().Be(OrderStage.Draft);

        var stored = (await VersionedOrder.Get(current.Id))!;
        stored.Version.Should().Be(2);
        stored.Stage.Should().Be(OrderStage.Draft);
        stored.Notes.Should().Be("edited");
    }
}
