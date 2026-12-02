---
id: JOBS-0012
slug: jobs-configuration-background-toggle-and-read-only-web-boot
type: ARCHITECTURE
domain: jobs
audience: [developers, architects, ai-agents]
status: current
date: 2026-12-02
last_updated: 2026-12-02
framework_version: v2.2.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: accepted decision record for Koan v2.2 Track V4 (Jobs half of WP-V4b; Frontier dogfood #27, #30, #40, #42) and the read-only boot part of 45299728b (dogfood #47), recorded retroactively; anchors verified by reading commits 542343ec3 and 45299728b and the tree at c7a7972f2
title: Bind Koan:Jobs, let a host stop background workers while still submitting, boot read-only web hosts, decouple embedding submission from the embedding worker, and ship the .Job namespace as a global using
related:
  - JOBS-0005
  - JOBS-0010
  - DATA-0182
  - DATA-0183
  - DATA-0187
---

# JOBS-0012: Bind `Koan:Jobs`, let a host stop background workers while still submitting, boot read-only web hosts, decouple embedding submission from the embedding worker, and ship the `.Job` namespace as a global using

> **Status: accepted on 2026-12-02** for Koan v2.2 Track V4 (Jobs half of `WP-V4b`) and the read-only boot
> part of commit `45299728b`, resolving Frontier dogfood items `#27`, `#30`, `#40`, `#42`, and `#47`.
> Recorded retroactively: the code shipped in commits `542343ec3` and `45299728b` without a decision record.
>
> This record is deliberately short. Each change is a small posture switch over existing Jobs, Outbox,
> and logging machinery, not a new execution model; they share one record because they serve one
> deployment shape, a web tier that submits work while a separate worker tier runs it.

## Context

A Frontier application split into a web tier and a worker tier and hit five gaps:

1. **`JobsOptions` ignored configuration (`#27`).** Only `services.Configure<JobsOptions>(...)` reached the
   options, so `appsettings.json` could not tune or disable Jobs per environment.
2. **No way to stop the worker without losing submission (`#27`, `#47`).** `EnableWorker = false` stopped the
   loop, but there was no host-wide switch, and a web host pointed at an `Access=ReadOnly` source refused to
   start with `koan.data.storage.jobs-read-only` (DATA-0183) even though it never runs a job.
3. **Turning off the embedding worker bypassed Jobs (`#30`).** With
   `Koan:Data:AI:EmbeddingWorker:Enabled=false`, `DataAiModule` skipped `IJobCoordinator` and only saved a
   bare `EmbedJob<T>` row that no running worker would ever pick up.
4. **`.Job` needed an extra `using` (`#42`).** The C# 14 `.Job` / `.Jobs` extension members live in
   `namespace Koan.Data.Core.Model` (`JobAccessorExtensions`), so a controller or handler that only calls
   `item.Job.Submit()` did not compile without `using Koan.Data.Core.Model;`.
5. **Koan overrode the host's logging configuration (`#40`).** `AddKoan()` added unconditional
   `Microsoft`/`System`/`Koan` filter rules, so `Logging:LogLevel:*` in `appsettings.json` lost, and every
   emulated `Mutate` logged two Information lines from `TransactionCoordinator`.

## Decision

1. **`Koan:Jobs` binds onto `JobsOptions`.** `AddKoanJobs` registers `AddKoanOptions<JobsOptions>("Koan:Jobs")`
   once (`JobsOptions.SectionPath`). Code configuration registered after it (`AddKoanJobs(configure)`, or
   `services.Configure<JobsOptions>(...)` after `AddKoan()`) runs later and wins.
2. **Two switches stop the worker; neither removes submission.**
   - `Koan:Jobs:Enabled` (`JobsOptions.Enabled`, default `true`) is the Jobs-only switch.
   - `Koan:BackgroundServices:Enabled` (default `true`) is a host-wide switch, read as a raw configuration
     key by `JobWorkerService`, `KoanJobsModule.Start`, and `KoanOutboxSweeper`.

   When either is `false`, `JobWorkerService` logs `[Koan.Jobs] background worker disabled via configuration`
   and returns, while `IJobCoordinator`, the ledger, and `.Job.Submit()` stay registered: submissions land
   in the ledger as `Queued` for another host to run. `EnableWorker` (the existing test seam) and
   `Mode = Inline` keep their meaning.
3. **Read-only web boot (`#47`).** `KoanJobsModule.Start` runs the DATA-0183 `jobs-read-only` refusal only
   when this host would run the worker (`Enabled`, `EnableWorker`, and `Koan:BackgroundServices:Enabled` all
   true). `KoanOutboxSweeper` returns without sweeping when background services are off or when
   `Data<KoanOutboxEntry, string>.StoragePolicy.ReadOnly`, and `KoanOutboxProcessor` no longer selects a
   read-only route to sweep.
4. **Embedding submission always goes through Jobs (`#30`).** The lifecycle enqueue path
   (`DataAiModule.QueueEmbeddingJobAsync`) uses `IJobCoordinator` whenever one is registered.
   `Koan:Data:AI:EmbeddingWorker:Enabled` now governs only the in-process `EmbeddingWorker` polling loop.
5. **`Sylin.Koan.Jobs` adds the namespace for implicit-usings projects (`#42`).** The package ships
   `build/Sylin.Koan.Jobs.targets` as both `build/` and `buildTransitive/` assets:

   ```xml
   <ItemGroup Condition="'$(ImplicitUsings)' == 'enable' or '$(ImplicitUsings)' == 'true'">
     <Using Remove="Koan.Data.Core.Model" />
     <Using Include="Koan.Data.Core.Model" />
   </ItemGroup>
   ```

   NuGet imports it into every project that references the package directly or transitively, so the SDK's
   generated global usings include `global using Koan.Data.Core.Model;`. The Remove-then-Include keeps one
   item if the project already declares it. A project with `ImplicitUsings` off is untouched. Source
   consumers get the same item from `build/Koan.SourceConsumer.targets` (BUILD-0076).
6. **Configured log levels win (`#40`).** `KoanLoggerFilterOptionsConfigure` reads `Logging:LogLevel:*` and
   adds each configured category rule before applying Koan defaults. It adds `Microsoft=Warning`,
   `System=Warning`, and `Microsoft.Hosting.Lifetime=Information` only when no rule names that category,
   and adds the `Koan` category default (Debug outside Production, Information in Production) only when
   `Logging:LogLevel:Default` is not configured. `TransactionCoordinator` logs "started" at Debug, and
   "committed its held transaction" at Debug for the `entity-mutate` transaction (Information otherwise).

### Configuration at a glance

```json
{
  "Koan": {
    "BackgroundServices": { "Enabled": false },
    "Jobs": { "Enabled": true, "PollInterval": "00:00:15", "DefaultMaxAttempts": 7 },
    "Data": { "Outbox": { "Mode": "Disabled" } }
  },
  "Logging": { "LogLevel": { "Koan": "Warning" } }
}
```

That file describes a web tier: it accepts and queues jobs, runs no Jobs worker and no outbox sweeper,
and keeps Koan's logs at Warning. The `Outbox:Mode` line is needed when the default source is a
held-transaction store set to `Access=ReadOnly` (see the limits below).

## Consequences

- **Positive:** One configuration key separates the web and worker tiers without code, and a read-only
  web tier boots.
- **Positive:** Disabling the embedding worker no longer strands embedding work; it queues on the Jobs ledger.
- **Positive:** `.Job` resolves without ceremony in implicit-usings projects, and application log levels
  are respected.
- **Changed behavior:** `Koan:Jobs:*` values in existing configuration files now take effect.
- **Changed behavior:** `Koan:Data:AI:EmbeddingWorker:Enabled=false` no longer means "do not use Jobs".

## Evidence

- `tests/Suites/Jobs/Koan.Jobs.Tests/JobsConfigAndBackgroundToggleSpec.cs`: section binding with code
  layered on top; `Koan:BackgroundServices:Enabled=false` leaves a submitted job `Queued` and unexecuted;
  `Logging:LogLevel:Koan`/`Microsoft` survive; a read-only default source boots with background services off
  and refuses with `jobs-read-only` when they are on.
- `tests/Suites/Jobs/Adapter.Sqlite/Koan.Jobs.Adapter.Sqlite.Tests/Specs/JobsReadOnlyStartupSpec.cs`: on
  SQLite, a read-only ledger source refuses with the worker on and starts with it off.
- `tests/Suites/Data/AI/Koan.Data.AI.Tests/EmbeddingWorkerDecouplingSpec.cs`: with the embedding worker
  disabled, save and update still submit `EmbedJob<T>` through the coordinator (`IsJobsManaged = true`).

## Known limits and follow-ups

- **A read-only web tier can still accept a submission it cannot store (Medium).** The coordinator stays
  registered, so `.Job.Submit()` on a host whose ledger source is `Access=ReadOnly` fails at write time
  instead of at startup. That host should not submit; nothing enforces it.
- **The outbox refusal is unchanged (Medium, by design).** `KoanDataCoreModule.DemandWritableOutbox`
  still refuses a read-only held-transaction default source unless `Koan:Data:Outbox:Mode=Disabled`;
  `Koan:BackgroundServices:Enabled=false` does not relax it. The SQLite read-only spec sets
  `Outbox:Mode=Disabled` explicitly.
- **`Koan:BackgroundServices:Enabled` is honored by three components only.** The in-process `EmbeddingWorker`
  and `TtlPurgeService` ignore it, and the key is a string literal in three files
  while `ConfigurationConstants.BackgroundServices.Section` goes unused (Low).
- **Requeue still uses the old coupling (Medium).** `EmbedJobExtensions.ResetAndEnqueueAsync`
  (`src/Koan.Data.AI/EmbedJobExtensions.cs:207`) still skips `IJobCoordinator` when the embedding worker
  is disabled, so `RequeueJob` / `RequeueJobById` on such a host write a `Pending` row nothing runs.
- **Option ordering.** `services.Configure<JobsOptions>(...)` registered before `AddKoan()` runs before the
  `Koan:Jobs` binding and is overwritten by any configured value (Low; documented).
- **Global using scope.** The global using is added only when `ImplicitUsings` is `enable` or `true`.
  It also brings every other `Koan.Data.Core.Model` type into scope in referencing projects.
