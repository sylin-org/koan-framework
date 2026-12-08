---
type: REFERENCE
domain: jobs
title: "Run retryable background work"
audience: [developers, operators, architects, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-07-22
  status: verified
  scope: Entity-first jobs, submission, persistence ladder, retry, scheduling, and inspection
---

# Run retryable background work

Use Koan Jobs when work must survive the request that created it, retry after failure, run later, or
run on a schedule. The work item is an Entity and its ledger is the queue; application code does not
declare a queue, worker, repository, or discovery attribute.

## Smallest useful job

Reference `Sylin.Koan.Jobs`, keep `AddKoan()`, and implement one discovered work type:

```csharp
public class SendDigest : Entity, IKoanJob<SendDigest>
{
    public string AccountId { get; set; } = "";

    public static async Task Execute(SendDigest job, JobContext context, CancellationToken ct)
    {
        var mailer = context.Services.GetRequiredService<IMailer>();
        await mailer.SendDigest(job.AccountId, ct);
    }
}

var job = new SendDigest { AccountId = account.Id };
await job.Job.Submit();
var status = await job.Job.Status();
```

`IKoanJob<T>` carries discovery. The in-memory runtime is the local floor; an eligible Data connector
adds a durable ledger, and a qualifying Communication connector can add cross-node wake hints. The
handler stays the same across those tiers.

### Wake stamp and lease heartbeat

The ledger decides; hints only hurry (JOBS-0009). With a durable ledger, a submission writes one of
sixteen framework-owned `WakeStamp` rows inside the same transaction, chosen at random so submitting
transactions do not queue on one row (JOBS-0010), and peers read them at short cadence — cross-node
discovery lands well under `PollInterval` with zero extra infrastructure. Referencing a
Communication connector adds instant signal-based wake on top. A missed hint costs one poll pass,
never work: polling remains the complete correctness mechanism. A running handler renews its lease
(`LeaseDuration`, renewal at ⅓ cadence); if another claimant takes the row mid-run, the loser
cancels and abandons without writing — no settle can clobber the new owner.

## Choose the dispatch regime

By default every worker competes for the next ready row through pull/CAS; that needs nothing from
you. A fleet that wants work *handed* to specific members instead — placement-aware assignment,
no hot-row contention on a deep shared shelf — opts in once (PMC-056):

```csharp
using Koan.Core;   // AddKoan()

builder.Services.AddKoanJobs(o =>
{
    o.Mode = JobMode.Normal;
    o.DispatchMode = JobDispatchMode.Reservation;
});
```

The senior live roster member coordinates: it releases reservations of confirmed-dead hands and
lapsed stamps, then hands the oldest due work to the least-loaded live hand ("a cookie to a named
hand"). The assignment lives on the job row itself — `ReservedFor`/`ReservedUntil` while queued —
so there is no side queue and no routing table: a fresh reservation binds exactly its hand, the
claim consumes it, and any hand may take a lapsed one. Seniority is derived from the shared fleet
roster; if the coordinator dies, the next-senior takes over at the death timeout without an election
protocol. Pull behavior automatically resumes for unreserved work.

| When you need | You get | What must already be true | Corrective failure if not |
|---|---|---|---|
| Handed-not-raced dispatch | Active assignment to live roster members, fenced claims as always | `Mode = JobMode.Normal` — a fleet exists | Composition throws at boot: *"Koan Jobs cannot honor DispatchMode.Reservation because the host runs Mode.Inline — submission executes synchronously on the caller and there is no fleet roster to reserve against. Remove the DispatchMode override, or set Mode.Normal."* |

Inspect the elected regime through `jobs:dispatch` in startup facts or `/.well-known/Koan/facts`.

## Add policy only when needed

| Need | Expression |
|---|---|
| Named action, retry cap, timeout, lane, or schedule | `[JobAction(...)]` |
| Linear multi-stage work | `[JobChain("first", "second")]` |
| Coalesce equivalent submissions | `[JobIdempotent(...)]` |
| Serialize work sharing a scarce resource | `[JobGate(...)]` or `[JobPool(...)]` |
| Require durable execution | `[JobPersistence(JobPersistenceMode.DataStore)]` |
| Permit independent actions on one instance | `[ParallelSafe]` |
| Entity-first recurring schedule | `Order.Schedule.Every("0 * * * *", ...)` or `TimeSpan` |
| Commit-safe job trigger on save/transition | `Order.Lifecycle.Enqueue<TJob>(ctx => ...)` |

Jobs are at-least-once. Make externally visible effects idempotent even when a coalesce key is used.
Durable mode rejects at composition when no referenced provider can honor it.

```csharp
builder.Services.AddKoan(() =>
{
    Order.Schedule.Every(TimeSpan.FromMinutes(15),
        where: o => o.Status == OrderStatus.Stale,
        action: async (order, sp, ct) => await order.Cancel(ct));

    Order.Lifecycle.AfterUpsert(_ => { }) // or directly:
        .Enqueue(ctx => ctx.Current.NeedsSync ? new SyncOrderJob { OrderId = ctx.Current.Id } : null);
});
```

`TEntity.Schedule.Every(...)` declares entity-scoped or host-scoped recurring work on a `TimeSpan`
or cron expression at composition time. `Lifecycle.Enqueue<TJob>(...)` (available on both
`EntityLifecycleBuilder<TEntity>` and `Lifecycle.States` transition rules) enlists `KoanOutboxEntry`
rows inside an active durable DB transaction (`Koan:Data:Outbox` / `OutboxOptions`, dispatched via
`IKoanOutboxProcessor.FlushPending`) or defers via `EntityContext.UncommittedScope` until an
enclosing hold or transaction commits
([DATA-0178](../../decisions/DATA-0178-declarative-entity-state-machine-auto-rest-mcp-verbs-and-commit-safe-bridges.md)).

## Submit one, many, or later

```csharp
await job.Job.Submit("retry", after: TimeSpan.FromMinutes(5));
await SendDigest.Jobs.Trigger("daily");

JobSubmission selected = await digests.Where(item => item.Ready).Submit();
JobSubmission streamed = await SendDigest.QueryStream(item => item.Ready).Submit();
```

Submit writes a new work item and never overwrites a stored one; when the handler returns, only the
members it changed are written back, onto the item as it is stored then, so a write another writer made
while the job ran survives. A member both changed is a conflict: nothing is written, and the attempt fails, so
the job retries on the stored item (JOBS-0010). A handler that asks to run again later — `Reschedule` or
`Backoff` — has what it changed written back the same way before its deferral, so its next run loads it (JOBS-0011).

A collection submission reports confirmed ledger acceptance, not execution. It is ordered,
sequentially backpressured, and not collection-atomic. Streaming bounds producer memory, not ledger
growth; model an explicit work window for very large sources.

## Steer a running attempt

`JobContext` can report progress, execute named steps (`context.Step(...)`), reschedule, back off a
shared resource, continue a chain, or stop a chain. Use at most one terminal control decision per
execution. Throwing is a failed attempt; a normal return is success. A handler that reschedules or
backs off keeps what it changed on its item, as a completed run does; one that throws
`RescheduleException` keeps nothing, as after any throw.

```csharp
await context.Step("fetch-balances", async token =>
{
    // Persists a crash-resumable checkpoint onto JobRecord.StepCheckpoints (durable: true by default),
    // updates asymptotic durable Progress, and forwards step events via AmbientStepBridge
    // to any enclosing AI trace scope; inner AiPlaybook.Step(...) calls update job progress.
    return await SyncBalances(job.AccountId, token);
}, durable: true, ct);

if (await IsRateLimited(job.AccountId, ct))
    context.Backoff(TimeSpan.FromMinutes(2), key: job.AccountId);
else
    await context.Progress(0.5, "halfway");
```

`JobContext.Step<TStep>(name, action, durable: true)` persists completed step outputs onto
`JobRecord.StepCheckpoints` so a restarted or retried attempt skips already-completed durable steps,
and connects bidirectionally with `AiPlaybook.Step(...)` via Core's `AmbientStepBridge` while keeping
Jobs and AI decoupled.

## Observe the lifecycle

Type-scoped observers fire **after** the durable write — past participles that react to what
happened, never intervene, and are throw-safe (a throwing observer is swallowed; settlement is
untouched). Each event carries the ledger `Record`, the typed `Model` when loaded, `Kind`, and
`Error`.

```csharp
builder.Services.AddKoan(() =>
{
    SendDigest.Jobs.OnCompleted(e => metrics.Mark(e.Record.WorkId));
    SendDigest.Jobs.OnFailed(e => alerting.Page(e.Error));
    SendDigest.Jobs.OnStalled(e => logger.LogWarning("reclaimed from a dead worker"));
});
```

Full set: `OnClaimed`, `OnCompleted`, `OnFailed`, `OnDeadLettered`, `OnRescheduled`, `OnCancelled`,
`OnStalled`, `OnAbandoned`. Observers are declared while the host composes (inside `AddKoan(() => ...)`,
`IConfiguredEntity.Configure` or a module registration) and belong to that host; a declaration with no
composing host throws.

## Configure, and split web and worker hosts

`JobsOptions` binds from the `Koan:Jobs` section; code configuration registered after `AddKoan()` wins
([JOBS-0012](../../decisions/JOBS-0012-jobs-configuration-background-toggle-and-read-only-web-boot.md)). A web
tier that should accept work but not run it sets `Koan:Jobs:Enabled=false` (Jobs only) or
`Koan:BackgroundServices:Enabled=false` (every periodic worker, the outbox sweeper included). Its `.Job.Submit()` calls still write
`Queued` rows to the shared ledger for the worker tier. Such a host skips the `jobs-read-only` startup check, so it
can boot against an `Access=ReadOnly` source; it must then not submit, and on a held-transaction store it also needs
`Koan:Data:Outbox:Mode=Disabled`.

## Inspect and correct

- Query status/progress from the job accessor and ledger. `Jobs.Query` and `Jobs.WithStatus` read one bounded page,
  newest first (`JobQuery.Page`, `JobQuery.Size`, 100 by default).
- Read startup and runtime facts for persistence tier, dispatch regime, schedules, lanes, and connector participation.
- Use `/health/ready` for selected durable dependencies.
- Treat retries, timeouts, cancellation, and redelivery as observable outcomes, not hidden worker logs.
- If a required durability or signal capability is absent, add the qualifying package/service or
  relax the job's declared requirement; do not register a parallel scheduler.

The [background jobs guide](../../guides/jobs-howto.md) owns the deeper recipes for chains, schedules,
gates, pools, cooperative control, and operational tuning.

For deterministic execution against an existing test host, reference `Sylin.Koan.Jobs.Testing`, configure
`EnableWorker=false` with normal mode, and create `JobsTestDriver.From(host.Services)`. The xUnit-free driver runs
the production scheduler and orchestrator; the test remains responsible for its host, fake clock, provider, and
assertions.
