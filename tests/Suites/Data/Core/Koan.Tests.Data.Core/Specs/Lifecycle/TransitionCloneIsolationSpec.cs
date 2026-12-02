using Koan.Data.Core.Model;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Core.Commands;
using Koan.Tests.Data.Core.Support;
using DataConstants = Koan.Data.Core.Infrastructure.Constants;

namespace Koan.Tests.Data.Core.Specs.Lifecycle;

/// <summary>
/// DATA-0184 / dogfood #5: an Entity-side transition prepares, guards and persists a detached working copy. The
/// caller's instance is untouched by a guard refusal or a lost compare-and-set, and adopts the committed values only
/// after the store accepted them. InMemory and the JSON aggregate store both commit the transition atomically.
/// </summary>
public sealed class TransitionCloneIsolationSpec
{
    private const string InMemoryAdapter = "inmemory";
    private const string JsonAdapter = "json";
    private const string SunsetClearance = "cleared for sunset";
    private const string SunsetRefusal = "Sunset requires clearance.";
    private const int Contenders = 20;

    private static readonly DateTimeOffset ApprovedStamp = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset RetiredStamp = new(2026, 12, 1, 17, 0, 0, TimeSpan.Zero);

    private enum ProposalStage
    {
        Draft,
        Approved,
        Retired
    }

    private sealed class Proposal : Entity<string>
    {
        [Identifier]
        public override string Id { get; set; } = default!;
        public ProposalStage Stage { get; set; }
        public string? Notes { get; set; }
        public List<string> Tags { get; set; } = [];
        public DateTimeOffset? ApprovedAt { get; set; }
        public DateTimeOffset? RetiredAt { get; set; }
    }

    private static Task<DataCoreRuntimeFixture> Boot() => DataCoreRuntimeFixture.CreateAsync(configureServices: _ =>
        Proposal.Lifecycle.States(p => p.Stage, sm => sm
            .Initial(ProposalStage.Draft)
            .On("approve", ProposalStage.Draft, ProposalStage.Approved,
                stamp: p => p.ApprovedAt = ApprovedStamp)
            .On("sunset", ProposalStage.Draft, ProposalStage.Retired,
                guard: p => p.Notes == SunsetClearance,
                guardMessage: SunsetRefusal,
                stamp: p => p.RetiredAt = RetiredStamp)));

    private static IDisposable Route(string adapter)
        => EntityContext.With(adapter: adapter, partition: $"transition-clone-{Guid.CreateVersion7():n}");

    [Theory]
    [InlineData(InMemoryAdapter)]
    [InlineData(JsonAdapter)]
    public async Task A_guard_refused_transition_leaves_no_mutate_stamp_or_state_residue_on_the_caller(string adapter)
    {
        await using var runtime = await Boot();
        using var route = Route(adapter);
        var proposal = await new Proposal { Id = "p-guard", Notes = "original", Tags = ["seed"] }.Save();

        Func<Task> sunset = () => proposal.Transition("sunset", p =>
        {
            p.Notes = "mutated";
            p.Tags.Add("leaked");
        });
        var refused = await sunset.Should().ThrowAsync<Refusal>();
        refused.Which.Reason.Kind.Should().Be(ReasonKind.Conflict);
        refused.Which.Reason.Text.Should().Be(SunsetRefusal);

        proposal.Notes.Should().Be("original", "the mutate ran on a detached working copy");
        proposal.Tags.Should().ContainSingle("a nested collection edit cannot reach the caller's graph").Which.Should().Be("seed");
        proposal.Stage.Should().Be(ProposalStage.Draft);
        proposal.RetiredAt.Should().BeNull("the stamp ran on the refused working copy");

        var stored = (await Proposal.Get(proposal.Id))!;
        stored.Stage.Should().Be(ProposalStage.Draft);
        stored.Notes.Should().Be("original");
        stored.RetiredAt.Should().BeNull();
    }

    [Theory]
    [InlineData(InMemoryAdapter)]
    [InlineData(JsonAdapter)]
    public async Task A_transition_that_lost_to_another_writer_refuses_and_leaves_the_caller_untouched(string adapter)
    {
        await using var runtime = await Boot();
        using var route = Route(adapter);
        var seeded = await new Proposal { Id = "p-cas", Notes = "original" }.Save();
        var winner = (await Proposal.Get(seeded.Id))!;
        var stale = (await Proposal.Get(seeded.Id))!;

        await winner.Transition("approve", p => p.Notes = "winner");

        Func<Task> lose = () => stale.Transition("approve", p => p.Notes = "mutated");
        var refused = await lose.Should().ThrowAsync<Refusal>();
        refused.Which.Reason.Kind.Should().Be(ReasonKind.Conflict);
        refused.Which.Reason.Word.Should().Be(DataConstants.Lifecycle.Transition);

        stale.Stage.Should().Be(ProposalStage.Draft);
        stale.Notes.Should().Be("original");
        stale.ApprovedAt.Should().BeNull();

        var stored = (await Proposal.Get(seeded.Id))!;
        stored.Stage.Should().Be(ProposalStage.Approved);
        stored.Notes.Should().Be("winner");
    }

    [Theory]
    [InlineData(InMemoryAdapter)]
    [InlineData(JsonAdapter)]
    public async Task A_committed_transition_leaves_the_caller_equal_to_the_stored_state(string adapter)
    {
        await using var runtime = await Boot();
        using var route = Route(adapter);
        var proposal = await new Proposal { Id = "p-ok", Notes = "draft", Tags = ["seed"] }.Save();

        var returned = await proposal.Transition("approve", p =>
        {
            p.Notes = "approved by ops";
            p.Tags.Add("ops");
        });

        returned.Should().BeSameAs(proposal, "await entity.Transition(...); entity.State keeps reading the outcome");
        proposal.Stage.Should().Be(ProposalStage.Approved);
        proposal.ApprovedAt.Should().Be(ApprovedStamp);
        proposal.Notes.Should().Be("approved by ops");
        proposal.Tags.Should().Equal("seed", "ops");

        var stored = (await Proposal.Get(proposal.Id))!;
        stored.Stage.Should().Be(proposal.Stage);
        stored.ApprovedAt.Should().Be(proposal.ApprovedAt);
        stored.Notes.Should().Be(proposal.Notes);
        stored.Tags.Should().Equal(proposal.Tags);
    }

    [Theory]
    [InlineData(InMemoryAdapter)]
    [InlineData(JsonAdapter)]
    public async Task Concurrent_entity_side_transitions_from_one_state_admit_exactly_one_winner(string adapter)
    {
        await using var runtime = await Boot();
        using var route = Route(adapter);
        var seeded = await new Proposal { Id = "p-race", Notes = "original" }.Save();
        var contenders = new Proposal[Contenders];
        for (var i = 0; i < contenders.Length; i++)
            contenders[i] = (await Proposal.Get(seeded.Id))!;

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = contenders.Select((contender, index) => Task.Run(async () =>
        {
            await start.Task;
            try
            {
                await contender.Transition("approve", p => p.Notes = $"writer-{index}");
                return (Refusal?)null;
            }
            catch (Refusal refusal)
            {
                return refusal;
            }
        })).ToArray();
        start.SetResult();
        var outcomes = await Task.WhenAll(attempts);

        outcomes.Count(static refusal => refusal is null).Should().Be(1, "the stored state admits one Draft -> Approved");
        outcomes.Where(static refusal => refusal is not null)
            .Should().HaveCount(Contenders - 1)
            .And.OnlyContain(refusal => refusal!.Reason.Kind == ReasonKind.Conflict);

        var winnerIndex = Array.FindIndex(outcomes, static refusal => refusal is null);
        var stored = (await Proposal.Get(seeded.Id))!;
        stored.Stage.Should().Be(ProposalStage.Approved);
        stored.Notes.Should().Be($"writer-{winnerIndex}");
        contenders[winnerIndex].Notes.Should().Be(stored.Notes);
        contenders.Where((_, index) => index != winnerIndex)
            .Should().OnlyContain(loser => loser.Stage == ProposalStage.Draft && loser.Notes == "original");
    }

    [Fact]
    public async Task A_transition_inside_a_deferring_scope_records_the_callers_instance_so_later_edits_commit()
    {
        await using var runtime = await Boot();
        using var route = Route(InMemoryAdapter);
        var proposal = await new Proposal { Id = "p-deferred", Notes = "draft" }.Save();

        using (EntityContext.Transaction("transition-deferred-commit"))
        {
            await proposal.Transition("approve");
            proposal.Stage.Should().Be(ProposalStage.Approved, "the caller reads the prepared state inside the scope");
            proposal.Notes = "edited after the transition";
            await EntityContext.Commit();
        }

        var stored = (await Proposal.Get(proposal.Id))!;
        stored.Stage.Should().Be(ProposalStage.Approved);
        stored.ApprovedAt.Should().Be(ApprovedStamp);
        stored.Notes.Should().Be("edited after the transition",
            "the scope records the caller's instance, as it did before transitions were isolated on a clone");
    }

    [Fact]
    public async Task A_transition_inside_a_rolled_back_scope_leaves_the_store_unchanged()
    {
        await using var runtime = await Boot();
        using var route = Route(InMemoryAdapter);
        var proposal = await new Proposal { Id = "p-rollback", Notes = "draft" }.Save();

        using (EntityContext.Transaction("transition-deferred-rollback"))
        {
            await proposal.Transition("approve", p => p.Notes = "approved");
            await EntityContext.Rollback();
        }

        var stored = (await Proposal.Get(proposal.Id))!;
        stored.Stage.Should().Be(ProposalStage.Draft);
        stored.Notes.Should().Be("draft");
        stored.ApprovedAt.Should().BeNull();
    }

    [Fact]
    public async Task The_json_aggregate_store_declares_and_honours_conditional_replacement()
    {
        await using var runtime = await Boot();
        using var route = Route(JsonAdapter);
        Data<Proposal, string>.Capabilities.Has(DataCaps.Write.ConditionalReplace).Should().BeTrue();
        var seeded = await new Proposal { Id = "p-json", Notes = "original" }.Save();

        (await new Proposal { Id = seeded.Id, Notes = "stale" }.ReplaceIf(p => p.Notes == "someone else"))
            .Should().BeFalse();
        (await Proposal.Get(seeded.Id))!.Notes.Should().Be("original");

        (await new Proposal { Id = seeded.Id, Notes = "replaced" }.ReplaceIf(p => p.Notes == "original"))
            .Should().BeTrue();
        (await Proposal.Get(seeded.Id))!.Notes.Should().Be("replaced");
    }
}
