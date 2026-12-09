using System.Security.Claims;
using Koan.Core.Hosting.App;
using Microsoft.Extensions.DependencyInjection;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Model;
using Koan.Tests.Data.Core.Support;
using DataConstants = Koan.Data.Core.Infrastructure.Constants;

namespace Koan.Tests.Data.Core.Specs.Lifecycle;

public sealed class EntityStateMachineSpec
{
    private static string NewPartition() => $"data-core-sm-{Guid.CreateVersion7():n}";

    private enum TicketStage
    {
        Draft,
        Open,
        Resolved,
        Closed
    }

    private sealed class Ticket : Entity<string>
    {
        [Identifier]
        public override string Id { get; set; } = default!;
        public string Title { get; set; } = "";
        public TicketStage Stage { get; set; }
        public string? Resolution { get; set; }
        public DateTimeOffset? ResolvedAt { get; set; }
    }

    private sealed class GuidTicket : Entity<Guid>
    {
        [Identifier]
        public override Guid Id { get; set; } = Guid.CreateVersion7();
        public TicketStage Stage { get; set; }
        public string? Note { get; set; }
    }

    private sealed class RoleAccessEvaluator : IEntityTransitionAccessEvaluator
    {
        public readonly List<(Type EntityType, string Verb, string Access)> Validated = [];

        public void ValidateDeclaration(Type entityType, string verb, string accessExpression)
            => Validated.Add((entityType, verb, accessExpression));

        public ValueTask<Reason?> Decide<TEntity>(TEntity entity, EntityTransitionInfo transition, ClaimsPrincipal user, CancellationToken ct)
            where TEntity : class
            => ValueTask.FromResult(transition.Access is null || user.IsInRole(transition.Access)
                ? null
                : Reason.Gated("access", $"Transition '{transition.Verb}' is not permitted."));
    }

    [Fact]
    public async Task Initial_state_is_enforced_on_insert_and_first_save()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create(configureServices: _ =>
        {
            Ticket.Lifecycle.States(t => t.Stage, sm => sm
                .Initial(TicketStage.Draft)
                .On("open", TicketStage.Draft, TicketStage.Open));
        });
        using var partition = runtime.UsePartition(NewPartition());

        var badInsert = async () => await new Ticket { Id = "t-bad-1", Title = "oops", Stage = TicketStage.Open }.Insert();
        var refusedInsert = await badInsert.Should().ThrowAsync<Refusal>();
        refusedInsert.Which.Reason.Kind.Should().Be(ReasonKind.Conflict);
        refusedInsert.Which.Reason.Word.Should().Be(DataConstants.Lifecycle.Transition);

        var badSave = async () => await new Ticket { Id = "t-bad-2", Title = "oops", Stage = TicketStage.Closed }.Save();
        await badSave.Should().ThrowAsync<Refusal>();

        var good = await new Ticket { Id = "t-good", Title = "valid", Stage = TicketStage.Draft }.Save();
        (await Ticket.Get(good.Id))!.Stage.Should().Be(TicketStage.Draft);
    }

    [Fact]
    public async Task Transition_runs_mutate_stamp_toState_guard_and_AfterTransition_only_for_matching_rule()
    {
        var hookLog = new List<string>();

        await using var runtime = await DataCoreRuntimeFixture.Create(configureServices: _ =>
        {
            Ticket.Lifecycle.States(t => t.Stage)
                .Initial(TicketStage.Draft)
                .On("open", TicketStage.Draft, TicketStage.Open)
                    .AfterTransition(ctx =>
                    {
                        hookLog.Add($"open:{ctx.Prior!.Stage}->{ctx.Current.Stage}");
                        return ValueTask.CompletedTask;
                    })
                .On("resolve", TicketStage.Open, TicketStage.Resolved,
                    guard: t => !string.IsNullOrWhiteSpace(t.Resolution),
                    guardMessage: "Resolution is required before resolving.",
                    stamp: t => t.ResolvedAt = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero))
                    .AfterTransition(ctx =>
                    {
                        hookLog.Add($"resolve:{ctx.Prior!.Stage}->{ctx.Current.Stage}");
                        return ValueTask.CompletedTask;
                    })
                .On("close", [TicketStage.Open, TicketStage.Resolved], TicketStage.Closed)
                    .AfterTransition(ctx =>
                    {
                        hookLog.Add($"close:{ctx.Prior!.Stage}->{ctx.Current.Stage}");
                        return ValueTask.CompletedTask;
                    });
        });
        using var partition = runtime.UsePartition(NewPartition());

        var ticket = await new Ticket { Id = "t-1", Title = "Login fails" }.Save();
        hookLog.Should().BeEmpty();

        // Normal property edit without state change must not trigger any AfterTransition.
        ticket.Title = "Login fails on Safari";
        await ticket.Save();
        hookLog.Should().BeEmpty();

        // Instance transition: Draft -> Open
        ticket = await ticket.Transition("open");
        ticket.Stage.Should().Be(TicketStage.Open);
        hookLog.Should().Equal("open:Draft->Open");

        // Guard refusal: missing Resolution
        var guardFail = async () => await ticket.Transition("resolve");
        var refused = await guardFail.Should().ThrowAsync<Refusal>();
        refused.Which.Reason.Kind.Should().Be(ReasonKind.Conflict);
        refused.Which.Reason.Text.Should().Be("Resolution is required before resolving.");
        ticket.Stage.Should().Be(TicketStage.Open, "a refused transition leaves the caller's instance in its stored state");
        (await Ticket.Get(ticket.Id))!.Stage.Should().Be(TicketStage.Open);

        // Static transition by string id with mutate -> stamp -> toState -> guard
        var resolved = await Ticket.Transition(ticket.Id, "resolve", t => t.Resolution = "Cleared stale session");
        resolved.Stage.Should().Be(TicketStage.Resolved);
        resolved.Resolution.Should().Be("Cleared stale session");
        resolved.ResolvedAt.Should().Be(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        hookLog.Should().Equal("open:Draft->Open", "resolve:Open->Resolved");

        // Chained rule from multiple FromStates
        var closed = await Ticket.Transition(ticket.Id, "close");
        closed.Stage.Should().Be(TicketStage.Closed);
        hookLog.Should().Equal("open:Draft->Open", "resolve:Open->Resolved", "close:Resolved->Closed");
    }

    [Fact]
    public async Task Same_from_and_to_verbs_are_disambiguated_by_InvokedTransitionKey()
    {
        var log = new List<string>();

        await using var runtime = await DataCoreRuntimeFixture.Create(configureServices: _ =>
        {
            Ticket.Lifecycle.States(t => t.Stage, sm => sm
                .Initial(TicketStage.Open)
                .On("resolve", TicketStage.Open, TicketStage.Closed)
                    .AfterTransition(_ => { log.Add("verb:resolve"); return ValueTask.CompletedTask; })
                .On("auto-close", TicketStage.Open, TicketStage.Closed)
                    .AfterTransition(_ => { log.Add("verb:auto-close"); return ValueTask.CompletedTask; }));
        });
        using var partition = runtime.UsePartition(NewPartition());

        var ticket = await new Ticket { Id = "t-ambig", Stage = TicketStage.Open }.Save();
        await Ticket.Transition(ticket.Id, "auto-close");

        log.Should().Equal("verb:auto-close");
    }

    private static readonly ClaimsPrincipal Agent = new(new ClaimsIdentity([new Claim(ClaimTypes.Role, "Agent")], "Test"));
    private static readonly ClaimsPrincipal Supervisor = new(new ClaimsIdentity([new Claim(ClaimTypes.Role, "Supervisor")], "Test"));

    private static void DeclareSupervisedTicket()
        => Ticket.Lifecycle.States(t => t.Stage, sm => sm
            .Initial(TicketStage.Draft)
            .On("open", TicketStage.Draft, TicketStage.Open)
            .On("close", TicketStage.Open, TicketStage.Closed, access: "Supervisor")
            .On("resolve", TicketStage.Open, TicketStage.Resolved,
                guard: t => !string.IsNullOrWhiteSpace(t.Resolution)));

    [Fact]
    public async Task States_statics_and_access_evaluator_report_and_enforce_permissions()
    {
        // The evaluator is this host's own service: no other host sees it, and nothing restores it afterwards.
        var evaluator = new RoleAccessEvaluator();
        await using var runtime = await DataCoreRuntimeFixture.Create(configureServices: services =>
        {
            services.AddSingleton<IEntityTransitionAccessEvaluator>(evaluator);
            DeclareSupervisedTicket();
        });
        using var partition = runtime.UsePartition(NewPartition());

        // The host validated its transition access declarations when it started.
        evaluator.Validated.Should().ContainSingle(v =>
            v.EntityType == typeof(Ticket) && v.Verb == "close" && v.Access == "Supervisor");

        Ticket.States.IsDeclared.Should().BeTrue();
        Ticket.States.All.Should().HaveCount(3);
        Ticket.States.AllowedFrom(TicketStage.Open).Select(t => t.Verb).Should().BeEquivalentTo(["close", "resolve"]);
        Ticket.States.Find("close")!.Access.Should().Be("Supervisor");

        var openTicket = new Ticket { Id = "t-open", Stage = TicketStage.Open, Resolution = null };

        // Agent lacks Supervisor role and Resolution is empty (guard false) -> neither allowed
        (await Ticket.States.AllowedFor(openTicket, Agent)).Should().BeEmpty();

        // Supervisor can close, still cannot resolve until Resolution is set
        (await Ticket.States.AllowedFor(openTicket, Supervisor)).Select(t => t.Verb).Should().Equal("close");

        await new Ticket { Id = "t-persist", Stage = TicketStage.Draft }.Save();
        await Ticket.Transition("t-persist", "open");

        // Access check denies agent
        var denied = async () => await Ticket.Transition("t-persist", "close", Agent);
        (await denied.Should().ThrowAsync<Refusal>()).Which.Reason.Kind.Should().Be(ReasonKind.Gated);

        // Supervisor succeeds
        var closed = await Ticket.Transition("t-persist", "close", Supervisor);
        closed.Stage.Should().Be(TicketStage.Closed);
    }

    [Fact]
    public async Task A_transition_access_evaluator_gates_only_the_host_that_registered_it()
    {
        // Two hosts side by side declare the same transition. Host A registers an evaluator; host B registers none.
        var evaluator = new RoleAccessEvaluator();
        await using var gated = await DataCoreRuntimeFixture.Create(configureServices: services =>
        {
            services.AddSingleton<IEntityTransitionAccessEvaluator>(evaluator);
            DeclareSupervisedTicket();
        });
        await using var ungated = await DataCoreRuntimeFixture.Create(configureServices: _ => DeclareSupervisedTicket());
        var partition = NewPartition();

        using (AppHost.PushScope(gated.Services))
        using (gated.UsePartition(partition))
        {
            await new Ticket { Id = "t-iso", Stage = TicketStage.Draft }.Save();
            await Ticket.Transition("t-iso", "open");
            var denied = async () => await Ticket.Transition("t-iso", "close", Agent);
            (await denied.Should().ThrowAsync<Refusal>()).Which.Reason.Kind.Should().Be(ReasonKind.Gated);
            (await Ticket.States.AllowedFor(new Ticket { Id = "t-probe", Stage = TicketStage.Open }, Agent)).Should().BeEmpty();
        }

        using (AppHost.PushScope(ungated.Services))
        using (ungated.UsePartition(partition))
        {
            // Host B declares access but has no evaluator: it warned once at start and lets the transition proceed (O14).
            ungated.Services.GetRequiredService<TransitionAccessNotice>().Warned.Should().BeTrue();
            (await Ticket.States.AllowedFor(new Ticket { Id = "t-probe", Stage = TicketStage.Open }, Agent))
                .Select(t => t.Verb).Should().Equal("close");
            await new Ticket { Id = "t-iso", Stage = TicketStage.Draft }.Save();
            await Ticket.Transition("t-iso", "open");
            (await Ticket.Transition("t-iso", "close", Agent)).Stage.Should().Be(TicketStage.Closed);
        }

        gated.Services.GetRequiredService<TransitionAccessNotice>().Warned.Should().BeFalse();
        evaluator.Validated.Should().ContainSingle("only host A's declaration reached host A's evaluator");
    }

    [Fact]
    public async Task A_malformed_access_on_a_contributed_transition_refuses_when_the_merged_plan_is_built()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create(configureServices: services =>
        {
            services.AddSingleton<IEntityTransitionAccessEvaluator>(new StrictAccessEvaluator());
            services.AddSingleton<IEntityLifecycleContributor>(new MalformedAccessContributor());
        });
        using var partition = runtime.UsePartition(NewPartition());

        var save = async () => await new GuidTicket { Stage = TicketStage.Draft }.Save();

        (await save.Should().ThrowAsync<Exception>()).Which.ToString().Should().Contain(StrictAccessEvaluator.Malformed);
    }

    private sealed class StrictAccessEvaluator : IEntityTransitionAccessEvaluator
    {
        public const string Malformed = "malformed transition access";

        public void ValidateDeclaration(Type entityType, string verb, string accessExpression)
        {
            if (accessExpression.Contains('!'))
                throw new InvalidOperationException($"{Malformed}: {entityType.Name}.{verb} '{accessExpression}'");
        }

        public ValueTask<Reason?> Decide<TEntity>(TEntity entity, EntityTransitionInfo transition, ClaimsPrincipal user, CancellationToken ct)
            where TEntity : class
            => ValueTask.FromResult<Reason?>(null);
    }

    private sealed class MalformedAccessContributor : IEntityLifecycleContributor
    {
        public bool AppliesTo(EntityDescriptor entity) => entity.EntityType == typeof(GuidTicket);

        public void Configure<TEntity>(EntityLifecycleBuilder<TEntity> lifecycle) where TEntity : class
        {
            if (lifecycle is not EntityLifecycleBuilder<GuidTicket> tickets) return;
            tickets.States(t => t.Stage, sm => sm
                .Initial(TicketStage.Draft)
                .On("close", TicketStage.Draft, TicketStage.Closed, access: "Supervisor!"));
        }
    }

    [Fact]
    public async Task Generic_key_and_sqlite_hold_transition_work_atomically()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create(
            includeSqlite: true,
            extraSettings: new Dictionary<string, string?> { ["Koan:Data:Sources:Default:Adapter"] = "sqlite" },
            configureServices: _ =>
            {
                GuidTicket.Lifecycle.States(t => t.Stage, sm => sm
                    .Initial(TicketStage.Draft)
                    .On("open", TicketStage.Draft, TicketStage.Open)
                    .On("resolve", TicketStage.Open, TicketStage.Resolved,
                        guard: t => !string.IsNullOrWhiteSpace(t.Note)));
            });

        var ticket = await new GuidTicket { Stage = TicketStage.Draft }.Save();

        var opened = await GuidTicket.Transition(ticket.Id, "open");
        opened.Stage.Should().Be(TicketStage.Open);

        var fail = async () => await GuidTicket.Transition(ticket.Id, "resolve");
        await fail.Should().ThrowAsync<Refusal>();

        var resolved = await GuidTicket.Transition(ticket.Id, "resolve", t => t.Note = "Verified");
        resolved.Stage.Should().Be(TicketStage.Resolved);
        (await GuidTicket.Get(ticket.Id))!.Note.Should().Be("Verified");
    }
}
