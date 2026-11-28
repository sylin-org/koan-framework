---
id: DATA-0178
slug: declarative-entity-state-machine-auto-rest-mcp-verbs-and-commit-safe-bridges
domain: Data
status: Accepted
date: 2026-11-27
title: Introduce Lifecycle.States declarative state machines with auto-projected REST and MCP transition verbs, commit-safe .Emits and .Enqueue bridges, and retire EntityModerationController
supersedes:
  - WEB-0048
related:
  - DATA-0171
  - DATA-0172
  - ARCH-0113
  - WEB-0086
  - WEB-0092
---

# DATA-0178: Introduce Lifecycle.States declarative state machines with auto-projected REST and MCP transition verbs, commit-safe .Emits and .Enqueue bridges, and retire EntityModerationController

## Context

`DATA-0171` added `.Transitions(...)` on `EntityLifecycleBuilder<TEntity>` as a minimal `(From, To)` tuple check inside `BeforeUpsert`. In real applications:

- Initial states on `Insert` (`Prior is null`) were never validated, and transitions could not declare named business verbs (`submit`, `approve`, `resolve`), business `guard` predicates, `access` rules, or state-entry `stamp` mutations.
- Exposing transitions over HTTP or MCP required either hand-writing controller actions and `[Mcp]` methods or inheriting the rigid 5-state `EntityModerationController` (`WEB-0048`).
- `Lifecycle.Emits<TEvent>` received only `TEntity` (`Current`) without `Prior`, lacked `EmitsOnRemove`, and offered no declarative `.Enqueue<TJob>()` bridge onto `Koan.Jobs` (`DataAiModule` had to hand-roll `UncommittedScope.AfterCommit` + `KoanContextCarrierRegistry` capture/restore).

**The business sentence:** declare an entity's state graph once in `Configure()` with `Lifecycle.States(...)`, and let Koan enforce initial states and guards on every write, project `POST /api/{entities}/{id}/{verb}` REST routes and `{entity}_{verb}` MCP tools automatically, and dispatch events and jobs only after commit.

```csharp
public class Ticket : Entity, IConfiguredEntity
{
    public TicketStatus Status { get; set; } = TicketStatus.Open;
    public string? Resolution { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }

    public static void Configure() => Lifecycle.States(t => t.Status, s => s
        .Initial(TicketStatus.Open)
        .On("triage", from: TicketStatus.Open, to: TicketStatus.Triaged)
            .Enqueue(ctx => new TriageTicketJob { TicketId = ctx.Current.Id })
        .On("resolve", from: [TicketStatus.Open, TicketStatus.Triaged], to: TicketStatus.Resolved,
            access: "role:agent",
            guard: t => !string.IsNullOrWhiteSpace(t.Resolution),
            stamp: t => t.ResolvedAt = EntityContext.Clock.GetUtcNow())
            .Emits(ctx => new TicketResolved(ctx.Current.Id, ctx.Prior!.Status))
        .On("reopen", from: TicketStatus.Resolved, to: TicketStatus.Open));
}
```

## Decision

1. **Introduce `Lifecycle.States(...)`, `TEntity.States`, and `.Transition(...)` (`Koan.Data.Core.Lifecycle`).**
   - `EntityStateMachineBuilder<TEntity, TState>` supports `.Initial(...)`, `.Word(...)`, and `.On(verb, from, to, access, guard, guardMessage, stamp)` returning `EntityTransitionRuleBuilder<TEntity, TState>`. Existing `.Transitions(...)` remains intact for tuple-only declarations.
   - `BeforeUpsert` validates `.Initial(...)` when `Prior is null` and enforces valid `(From, To)` transitions and `guard` predicates across `Save()`, `Insert()`, `Patch()`, `UpsertMany()`, and `Batch()`.
   - `await entity.Transition(verb, mutate, ct)` and `await TEntity.Transition(id, verb, mutate, ct)` execute inside an atomic hold or CAS scope, while `TEntity.States.AllowedFor(instance, user)` projects caller-permitted next transitions.
2. **Upgrade `.Emits` (`Koan.Communication`) and introduce commit-safe `.Enqueue` (`Koan.Jobs`).**
   - `EntityLifecycleBuilder<TEntity>` gains `.Emits(Func<EntityLifecycleContext<TEntity>, TEvent?>)` (exposing both `Prior` and `Current`) and `.EmitsOnRemove<TEvent>(...)`.
   - Both `EntityLifecycleBuilder<TEntity>` and `EntityTransitionRuleBuilder<TEntity, TState>` expose `.Emits(...)` and `.Enqueue<TJob>(...)`, deferring execution via context-preserving `ITransactionCoordinator.AfterCommitWithContext` whenever `EntityContext.UncommittedScope` is active.
3. **Auto-project REST transition actions (`Koan.Web`) and governed MCP tools (`Koan.Mcp`).**
   - `EntityStateTransitionConvention` (`IApplicationModelConvention`) projects `POST {id}/{verb}` onto non-`[Declared]` `EntityWriteController<TEntity>` subclasses (skipping any verb overridden by an explicit controller action), enforcing entity write gates, transition `access:`, `EntityAccess<TEntity>` `Update` constraints, optional partial JSON body field access, and `If-Match` concurrency via `IEntityEndpointService<TEntity>.Transition`.
   - `DescriptorMapper` and `EndpointToolExecutor` automatically project `{entity}_{verb}` MCP tools for `[Mcp]` entities with declared state transitions under the same authorization, `EntityAccess<TEntity>`, and `[Privileged]` redaction rules.
4. **Retire `EntityModerationController` and `Koan.Web.Extensions.Moderation`.** The fixed 5-state moderation controller and its flow types are removed in favor of `Lifecycle.States`.

## Consequences

- **Positive:** One declarative state machine drives persistence integrity, domain verbs, REST routes, MCP tools, domain events, and background jobs with zero boilerplate.
- **Positive:** Eliminates manual `UncommittedScope` + `KoanContextCarrierRegistry` plumbing when triggering jobs from entity writes.
- **Negative / Migration:** Applications inheriting `EntityModerationController` migrate to `EntityController<TEntity>` + `Lifecycle.States(...)`.

## Coalescence

- **Owners:** `Koan.Data.Core` (`EntityStateMachine`, `EntityStateTransitionExecutor`, `AfterCommitWithContext`), `Koan.Communication` (`EntityEventGatewayExtensions`), `Koan.Jobs` (`EntityLifecycleJobExtensions`), `Koan.Web` (`EntityStateTransitionConvention`, `StateTransitionGateFilter`, `EntityEndpointService.Transition`), and `Koan.Mcp` (`DescriptorMapper`, `EndpointToolExecutor`).
- **Deleted:** `EntityModerationController`, `IModerationFlow`, `StandardModerationFlow`, `IModerationValidator`, `FlowResult`, `TransitionContext`, and `AddEntityModerationController`.
