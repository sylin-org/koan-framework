---
id: AI-0045
slug: entity-schedules-and-composable-playbook-and-job-step-pipelines
domain: AI
status: Accepted
date: 2026-11-27
title: Introduce Entity.Schedule.Every(...) recurring sweeps and composable Step(...) pipelines across AiPlaybook and JobContext
related:
  - AI-0043
  - DATA-0172
  - DATA-0178
  - JOBS-0010
  - JOBS-0011
---

# AI-0045: Introduce Entity.Schedule.Every(...) recurring sweeps and composable Step(...) pipelines across AiPlaybook and JobContext

## Context

Recurring entity maintenance (overdue invoices, stale sessions, periodic re-scoring) previously required authoring a separate `IKoanJob<T>` entity class even when the logic was a single query-driven transition on an existing business `Entity`. Meanwhile, multi-step `AiPlaybook<TIn, TOut>` and `IKoanJob<T>` executions lacked a shared step primitive that automatically emitted both `AiStepReceipt` / live SSE `step.started` & `step.completed` frames and `JobContext` progress updates without coupling `Koan.AI` and `Koan.Jobs` directly.

**The business sentence:** attach recurring schedules directly to any `Entity` in `Configure()` via `Invoice.Schedule.Every(...)`, and wrap multi-stage work in `await Step("vision", ct => ...)` inside any `AiPlaybook` or `IKoanJob` to get automatic step timing receipts, live SSE trace frames, and background job progress.

```csharp
public class Invoice : Entity, IConfiguredEntity
{
    public InvoiceStatus Status { get; set; }
    public DateTimeOffset DueAt { get; set; }

    public static void Configure() => Schedule.Every(
        "0 * * * *",
        where: i => i.Status == InvoiceStatus.Sent && i.DueAt < EntityContext.Clock.GetUtcNow(),
        action: (i, ct) => i.Transition("mark-overdue", ct: ct));
}
```

## Decision

1. **Introduce `TEntity.Schedule` (`EntityScheduleStatics<TEntity>`) and host-scoped `EntitySchedulePlan` (`Koan.Jobs`).** Any `IEntity` can register cron or `TimeSpan` interval rules (`Every(cronOrInterval, where, action, batchSize)` or `Every(cronOrInterval, run)`) inside `IConfiguredEntity.Configure()`. `JobScheduler` executes due entity schedules under `TimeProvider` with non-overlapping execution guards and scoped DI resolution.
2. **Introduce `AmbientStepBridge` (`Koan.Core.Observability`) and `Step(...)` on `AiPlaybook<TIn, TOut>` and `JobContext`.**
   - `Koan.Core` owns two decoupled `AsyncLocal` sinks (`IWorkStepProgressSink` and `IAiStepTraceSink`) so `Koan.AI` and `Koan.Jobs` remain independent of each other.
   - `AiPlaybook<TIn, TOut>.Step(...)` emits `step.started` and `step.completed` `AiStepReceipt`s into `AiTraceScope` (preserving inner token counts without double-counting) and forwards progress to `JobContext.Current` when running inside a job.
   - `JobContext.Step(...)` updates asymptotic `JobContext.Progress` and forwards step telemetry into `AiTraceScope` when running inside a traced AI stream.

## Consequences

- **Positive:** Plain entities gain cron and interval automation without extra `IKoanJob` ceremony, testable deterministically via `FakeTimeProvider`.
- **Positive:** `AiPlaybook` and `IKoanJob` share a symmetric `Step(...)` authoring experience that lights up live SSE traces and Side Rail progress bars automatically.

## Coalescence

- **Owners:** `Koan.Core` (`AmbientStepBridge`), `Koan.AI` (`AiPlaybook.Step`, `AiTraceScope`), and `Koan.Jobs` (`EntitySchedulePlan`, `EntityScheduleAccessor`, `JobScheduler`, `JobContext.Step`).
