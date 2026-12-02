---
id: AI-0046
slug: crash-resumable-durable-step-checkpointing-and-run-durable
type: ARCHITECTURE
domain: ai
audience: [developers, architects, ai-agents]
status: current
date: 2026-11-28
last_updated: 2026-12-01
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: reviewed
  scope: JobRecord.StepCheckpoints, ClaimedRow.Write replay, IDurableStepCheckpointSink, and AiPlaybook.RunDurable / PlaybookRunRecord
title: Persist crash-resumable Step<TStep> checkpoints in JobRecord and introduce AiPlaybook.RunDurable backed by PlaybookRunRecord
related:
  - AI-0045
  - AI-0043
  - JOBS-0010
  - JOBS-0011
---

# AI-0046: Persist crash-resumable Step<TStep> checkpoints in JobRecord and introduce AiPlaybook.RunDurable backed by PlaybookRunRecord

## Context

`AI-0045` introduced `Step(name, ...)` across `AiPlaybook<TIn, TOut>` and `JobContext` for progress reporting and SSE tracing, while `JOBS-0010` and `JOBS-0011` ensured lease-fenced job claims and cooperative deferral durability. However, multi-step AI pipelines and background jobs still lost all completed intermediate results whenever a process crashed, a lease expired, or a later step failed and retried:

1. **Completed expensive AI steps re-executed from scratch on retry.** If step 1 (vision extraction) and step 2 (embedding/classification) succeeded and step 3 (external webhook or synthesis) threw a transient error, retrying the job re-paid the token cost and latency of steps 1 and 2.
2. **`AiPlaybook` lacked standalone crash-resumable execution outside `Koan.Jobs`.** Applications invoking a multi-step `AiPlaybook` directly from a controller, CLI, or custom worker had no durable run record to resume from by `runId` after an interruption.

**The business sentence:** wrap stages in `await Step<TResult>("extract", ...)` inside any `IKoanJob` or call `await playbook.RunDurable(runId, input, ct)` and get deterministic replay of completed step outputs across retries and process restarts, using the application's existing data store with zero per-adapter code.

```csharp
var extracted = await Step<InvoiceFacts>("extract", ct => Ai.Understand<InvoiceFacts>(doc, ct), ct);
var enriched  = await Step<VendorMatch>("match", ct => MatchVendorAsync(extracted, ct), ct);

// Or standalone outside Koan.Jobs:
var result = await InvoicePlaybook.RunDurable(runId: $"inv-{invoice.Id}", input: invoice, ct);
```

## Decision

1. **Persist `Step<TStep>(name, ...)` outputs in `JobRecord.StepCheckpoints` via `ClaimedRow.Write`.**
   - Add `StepCheckpoints` (`Dictionary<string, string>` serialized with `KoanJson.WireOptions`) to `JobRecord` (`Koan.Jobs`). Because `JobRecord : Entity, IAmbientExempt`, step checkpoints ride the existing data layer across every durable store with zero per-adapter code.
   - `JobContext.Step<TStep>(name, run, ct)` checks `JobRecord.StepCheckpoints` for a recorded payload under `name` before executing `run`:
     - **Cache hit (replay):** Deserializes the stored `TStep` output via `KoanJson.WireOptions`, emits trace/progress telemetry marking the step replayed, and returns without re-invoking `run`.
     - **Cache miss:** Executes `run`, serializes the `TStep` output with `KoanJson.WireOptions`, and persists it immediately via `ClaimedRow.Write` (`JOBS-0010` compare-on-revision claim fence), ensuring a lost lease cannot overwrite a newer worker's state.

2. **Bridge `AiPlaybook.Step<TStep>(...)` via `IDurableStepCheckpointSink` in `AmbientStepBridge`.**
   - Extend `AmbientStepBridge` (`Koan.Core.Observability`) with `IDurableStepCheckpointSink` (`TryGetCheckpointAsync<TStep>` / `SaveCheckpointAsync<TStep>`) so `Koan.AI` and `Koan.Jobs` remain decoupled.
   - When an `AiPlaybook` runs inside a `JobContext` or a `RunDurable` scope, `AiPlaybook.Step<TStep>(name, ...)` automatically reads and writes checkpoints through the active `IDurableStepCheckpointSink`.

3. **Add `AiPlaybook.RunDurable(runId, input, ct)` backed by `PlaybookRunRecord : Entity` in `Koan.Data.AI`.**
   - `PlaybookRunRecord : Entity` persists run identity (`Id = runId`), playbook type, serialized input hash/payload, run status (`Running`, `Completed`, `Failed`), `StepCheckpoints`, and final serialized output across whichever data store the host configures.
   - Calling `RunDurable(runId, input, ct)` reloads an existing `PlaybookRunRecord` when present: if `Completed`, returns the persisted output immediately; if `Running` or `Failed` from an interrupted attempt, opens an `IDurableStepCheckpointSink` backed by `PlaybookRunRecord` and resumes execution, replaying every previously checkpointed step deterministically.

## Consequences

- **Positive:** Multi-step AI jobs and playbooks skip already-completed LLM, vision, and API steps after transient failures, lease reclaims, or host restarts.
- **Positive:** Step durability works identically on SQLite, PostgreSQL, SQL Server, MySQL, MongoDB, and `InMemory` through `JobRecord` and `PlaybookRunRecord` without adapter-specific checkpoint tables.
- **Negative / Neutral:** Step outputs `TStep` must be serializable via `KoanJson.WireOptions`, and step names within a single job or durable playbook run must uniquely identify deterministic checkpoints.

## Coalescence

- **Owners:** `Koan.Core` (`AmbientStepBridge`, `IDurableStepCheckpointSink`), `Koan.Jobs` (`JobRecord.StepCheckpoints`, `JobContext.Step<TStep>`), `Koan.AI` (`AiPlaybook.Step<TStep>`), and `Koan.Data.AI` (`PlaybookRunRecord`, `AiPlaybook.RunDurable`).

## Clarification (v2.1 S-B)

> **2026-12-01, Frontier dogfood #1/#10.** This note corrects how the decision above names the shipped API; the decision itself is unchanged.

`RunDurable` shipped as a **static** method on the non-generic `AiPlaybook` class (`src/Koan.AI/Work/AiPlaybook.cs`), not as an instance method on a playbook and not with an `input` argument. The run is the delegate you pass:

```csharp
public static Task<TOut> RunDurable<TOut>(string runId, Func<CancellationToken, Task<TOut>> run, CancellationToken ct = default);
public static Task RunDurable(string runId, Func<CancellationToken, Task> run, CancellationToken ct = default);
```

So the Context example `InvoicePlaybook.RunDurable(runId: ..., input: invoice, ct)` and the Decision text `AiPlaybook.RunDurable(runId, input, ct)` read, in the shipped API, as:

```csharp
var result = await AiPlaybook.RunDurable($"inv-{invoice.Id}", token => InvoicePlaybook.Run(invoice, token), ct);
```

Here `InvoicePlaybook.Run` stands for the playbook's own static entry point, as in the [durable AI workflows recipe](../recipes/build-durable-ai-workflows.md).

A completed run returns its persisted `TOut` without invoking the delegate; an interrupted or failed run invokes it again inside a checkpoint scope, so every `Step<TStep>(name, ...)` that already completed replays its stored output. The run store is `IDurablePlaybookRunStore` from the host (`PlaybookRunRecord` through `Koan.Data.AI`), falling back to an in-memory store when none is registered.
