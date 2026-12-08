---
type: REFERENCE
domain: jobs
title: "Background jobs"
audience: [ai-agents, developers]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: passed
  scope: docs/capabilities/work/background-jobs.md - cold subagent journey against published feed; updated for Entity.Schedule.Every, JobContext.Step, and commit-safe Lifecycle.Enqueue<TJob>
---

# Background jobs

Return a receipt now, then let an Entity own retryable or scheduled work whose progress and failure
remain inspectable.

## You need

| Piece | Package | Note |
|---|---|---|
| Job Entity, execution, ledger, retries, `JobContext.Step`, and `Entity.Schedule.Every` | `Sylin.Koan.Jobs` | implement `IKoanJob<T>`, submit via `.Job`, enqueue via `Lifecycle.Enqueue<TJob>`, or sweep via `TEntity.Schedule.Every(...)` |
| Deterministic execution in tests (optional) | `Sylin.Koan.Jobs.Testing` | drives the production engine without waiting on wall time |
| Durable restart survival | an eligible durable Data connector | the in-memory floor alone cannot survive process loss |

Verified against: `Sylin.Koan.App` 1.0.8, `Sylin.Koan.Jobs` 1.0.9 or newer, durable ledger via `Sylin.Koan.Data.Connector.Sqlite` 1.0.14 or newer (patch releases compatible). SQLite needs no configuration — the reference is the whole step.

## The constraint box

> **The constraint:** Jobs are at-least-once. The handler must be idempotent or detect duplicates;
> scheduling is not exactly-once execution, and staged input must remain available until success so
> a retry or restarted host can read it again.

## Choose the work shape

| Need | Entity expression |
|---|---|
| One retryable action | one `Entity, IKoanJob<T>` with static `Execute` |
| Structured crash-resumable progress steps | `await ctx.Step("step-name", async token => ..., durable: true)` inside `Execute` (persists checkpoints onto `JobRecord.StepCheckpoints`, updates asymptotic progress, and bridges `AiPlaybook.Step` + live AI traces) |
| Trigger a job safely on Entity save or state transition | `Lifecycle.Enqueue<TJob>(ctx => ...)` or `.On(...).Enqueue<TJob>(...)` (enlists `KoanOutboxEntry` in the active DB transaction via `Koan:Data:Outbox`, or defers via `AfterCommitWithContext` on non-durable stores) |
| Sweep matching entities on a cron or interval | `TEntity.Schedule.Every("00:15:00", where: e => ..., action: ...)` inside `IConfiguredEntity.Configure()` |
| Several named actions on one receipt | `[JobAction]` declarations and `ctx.Action` |
| A scheduled singleton | type-level `.Jobs.Trigger(...)` and schedule policy |
| Several ordered stages | a declared Job chain, only when each stage has a meaningful checkpoint |

## Leaves

- **Build and durability proof:** [run work in background](../../recipes/run-work-in-background.md)
- **Full Entity-shaped contract:** [Jobs guide](../../guides/jobs-howto.md)
- **Runtime contract:** [Jobs reference](../../reference/jobs/index.md)

Tenant context is captured at submission and restored before execution when Tenancy is active. Prove
that boundary whenever a Job reads tenant-owned Data, Storage, or vectors.

With a durable ledger, submissions bump one of a few framework-owned wake-stamp rows in the same
transaction and peers discover work at short-probe cadence — no extra infrastructure; a Communication
connector makes wake instant (JOBS-0009, JOBS-0010). Long-running handlers renew their lease automatically; a handler that loses
its lease abandons without settling rather than racing the new claimant.

A web tier can accept work and leave execution to a worker tier: set `Koan:Jobs:Enabled=false` (or the
host-wide `Koan:BackgroundServices:Enabled=false`, which holds every periodic worker) on the web host and `.Job.Submit()` still queues to the shared
ledger (JOBS-0012). `JobsOptions` binds from the `Koan:Jobs` section.
