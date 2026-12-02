---
type: ARCHITECTURE
domain: framework
title: "Koan v2.2 Epic — Zero-Hazard NativeAOT, AI Middleware & Dogfood Ergonomics"
audience: [maintainers, architects, ai-agents]
status: active
last_updated: 2026-12-01
framework_version: v2.1
validation:
  date_last_tested: 2026-12-01
  status: reviewed
  scope: post-v2.1 epic closing bounded AOT hazards and Frontier Chapters 1-3 dogfood intake
---

# Koan v2.2 Epic — Zero-Hazard NativeAOT, AI Middleware & Dogfood Ergonomics

> **Baseline:** Certified commit `15abc1efc` on `arch/greenfield-v2` (`Koan v2.1` complete: `100/100` packages ready, `60` claims, `86` CoreOnly suites / `7,451` passed / `0` failed, `aot-verify.ps1 -Connectors Sqlite` GREEN).
> **Live Ledger:** [PROGRESS.md](PROGRESS.md)
> **Turnkey Prompts:** [ORCHESTRATOR-PROMPT.md](ORCHESTRATOR-PROMPT.md)

---

## 0. Mandatory Orchestration & Anti-Bureaucracy Laws

Every agent executing this Epic MUST follow these operational rules without exception:

1. **Mandatory Multi-Agent Orchestration (Never Solo-Code):**
   - The top-level session acts **strictly as Orchestrator and Diff Reviewer**, never writing production or test files directly.
   - Every Track (`V1`–`V5`) is pre-sliced into **strictly file-disjoint Work Packages (`WP-V*a`, `WP-V*b`)**.
   - Launch all disjoint Worker Subagents for a Track **in parallel in a single turn** (preferring fast worker tiers such as `sonnet` or `flash` where selectable rather than burning high-reasoning tokens inside leaf workers).
2. **Zero In-Worker Builds or Scripts:**
   - Leaf workers ONLY read and edit their explicitly owned files. Running `dotnet build`, `dotnet test`, `git commit`, or PowerShell gates inside a worker is **forbidden** (parallel MSBuild invocations lock `obj/` and waste minutes).
3. **Strict Anti-Bureaucracy Cap (High-Signal Code Only):**
   - **No Source-Scanner Meta-Tests:** Writing C# specs that scan `.cs` files on disk (`*GuardSpec.cs`), check reflection visibility, or duplicate `scripts/aot-lint.ps1` / `Koan.Packaging` is **forbidden**.
   - **Concise Behavioral Specs Only:** Add at most **1 behavioral spec file (`<= 140` lines, `2–4` `[Fact]`s)** per work package exercising the real runtime seam end-to-end.
   - **Never Punt with `Skip`:** Never commit `[Fact(Skip = "Escalated...")]`. Read the call stack, locate the root cause, and fix it cleanly.
   - **One Serialized Gate Pass per Track:** After parallel workers finish, run `dotnet build Koan.sln -p:NuGetAudit=false` once, run ONLY the 1–3 directly modified test suites (`--no-build`), and run `green-ratchet.ps1 -CoreOnly -FullDocs` **once** right before the Track's atomic commit.
4. **Checkout & Contributor Laws ([CLAUDE.md](../../../CLAUDE.md), [MEMORY.md](../../MEMORY.md)):**
   - Run `git status --porcelain` before starting any Track (must be empty) and verify `git diff --cached --name-only` before every commit.
   - Zero `Async` suffixes on new public members; zero `dynamic`, `MetadataToken`, or unguarded value-type `MakeGenericMethod`/`MakeGenericType`; additive public signatures only (new overloads or `init` properties, never optional parameters on existing public methods); escape literal `\$` in Markdown prose outside backticks.

---

## Track Overview

| Track | Title | Work Packages | Origin |
|---|---|---|---|
| **V1** | Zero-Hazard NativeAOT Completion & Guard-Spec De-Bloat | `WP-V1a`, `WP-V1b` | `ARCH-0150` 7 bounded hazards + `S-B` audit |
| **V2** | AI Pipeline Middleware, Reasoning Ergonomics & Election Diagnostics | `WP-V2a`, `WP-V2b` | Frontier dogfood `#8`, `#9b`, `#18`, `#29`, `#44` (`AI-0048`) |
| **V3** | Versioned Write Safety, Partition Ergonomics & Bulk Bootstrap Import | `WP-V3a`, `WP-V3b` | Frontier dogfood `#17`, `#24`, `#26`, `#32`, `#38`, `#43`, `#46` (`DATA-0185`) |
| **V4** | Dynamic Metabag Filtering, Brownfield `Columns` & Jobs/Logging Polish | `WP-V4a`, `WP-V4b` | Frontier dogfood `#13`, `#27`, `#30`, `#36`, `#37`, `#39`, `#40`, `#42`, `#45` |
| **V5** | External Source-Consumer Bundle & Unmanifested Module Diagnostics | `WP-V5a`, `WP-V5b` | Frontier dogfood `#4`, `#21` |

---

## Track V1 — Zero-Hazard NativeAOT Completion & Guard-Spec De-Bloat

**Goal:** Eliminate all 7 remaining non-Entity value-type `MakeGenericMethod`/`MakeGenericType` hazards in `src/` so `scripts/aot-lint.ps1` runs with `$knownHazards = @()` (zero warnings, hard failure on any unapproved site), and remove the 5 copy-pasted C# source-scanner `*ReflectiveGenericGuardSpec.cs` files duplicated across test projects.

### `WP-V1a` — Web & Core Open-Generic Value-Type Elimination
- **Owns:**
  - `src/Koan.Web/Authorization/AccessGateRegistrar.cs`
  - `src/Koan.Web/Controllers/CommandEndpointRegistry.cs`
  - `src/Koan.Web/Controllers/CommandEndpointController.cs` (or command endpoint dispatch files in `src/Koan.Web/Controllers/**`)
  - `src/Koan.Web/Transformers/Initialization/WebTransformersBootstrap.cs`
  - `src/Koan.Web/Authorization/AccessProjection.cs`
  - `src/Koan.Core/ServiceCollectionDecoratorExtensions.cs`
  - `tests/Fixtures/AotRelational/**`
- **Delivers:**
  1. **`[Command]` value-type `TResult` (`AccessGateRegistrar.cs:41` & `CommandEndpointRegistry.cs:117`):** Route `ICommand<TResult>` HTTP execution through a single-type-parameter `CommandEndpointController<TCommand>` (dispatching via a generated or boxed `ICommandInvoker<TCommand>` / `ICommandHandler` wrapper that boxes `TResult` to `object?` at registration or compile time) so `TCommand` (always a class) is the only runtime generic argument — or refuse value-type `TResult` only when dynamic code is unavailable if no non-generic invoker exists; prefer supporting value-type `TResult` cleanly via an untyped invoker delegate! Add a `[Command]` returning `int` or `Guid` to `tests/Fixtures/AotRelational` and exercise it in `ValueKeyFloor.Http`.
  2. **`WebTransformersBootstrap.cs:90`:** Guard or dispatch `IEntityTransformer<TEntity, TShape>` without closing over a value-type `TShape` under NativeAOT (`if (shapeType.IsValueType && !RuntimeFeature.IsDynamicCodeSupported)` corrective `NotSupportedException`, or box-adapted registration), with `RequiredGuard` recorded if kept on allowlist.
  3. **`AccessProjection.cs:27`:** Replace `typeof(Envelope<>).MakeGenericType(payload.GetType())` with a non-generic `AccessEnvelope` that preserves the **exact wire JSON shape** tested by `FieldAccessSpec` (serialize `payload` with `JsonSerializer.SerializeToElement(payload, payload.GetType(), serializerOptions)` or `[JsonPropertyName(...)]` matching `Envelope<T>`'s exact property names/casing).
  4. **`ServiceCollectionDecoratorExtensions.cs:239`:** Guard `decoratorOpenGeneric.MakeGenericType(genericArgs)` with `if (!RuntimeFeature.IsDynamicCodeSupported && Array.Exists(genericArgs, static t => t.IsValueType)) throw new NotSupportedException(...)` and move to `$allowlist` with `RequiredGuard`.

### `WP-V1b` — `Data.AI` Value-Type Dispatch, Zero-Hazard `aot-lint.ps1` & Scanner De-Bloat
- **Owns:**
  - `src/Koan.Data.AI/PlaybookJob.cs`
  - `src/Koan.Data.AI/Workers/MediaAnalysisExecutor.cs`
  - `scripts/aot-lint.ps1`
  - `docs/decisions/ARCH-0150-nativeaot-value-key-dispatch-and-scheduled-aot-floor.md`
  - Delete the 5 duplicate C# source-scanner files:
    - `tests/Suites/Data/Core/Koan.Tests.Data.Core/Specs/Aot/ReflectiveGenericGuardSpec.cs`
    - `tests/Suites/AI/Unit/Koan.Tests.AI.Unit/Specs/Caching/AiReflectiveGenericGuardSpec.cs`
    - `tests/Suites/Cache/Topology/Koan.Tests.Cache.Topology/Specs/CacheReflectiveGenericGuardSpec.cs`
    - `tests/Suites/Data/Analytics/Koan.Data.Analytics.Tests/Specs/AnalyticsReflectiveGenericGuardSpec.cs`
    - `tests/Suites/Mcp/Koan.Mcp.Conformance.Tests/McpReflectiveGenericGuardSpec.cs`
- **Delivers:**
  1. Eliminate or guard value-type `TOut`/`TTarget` closes in `PlaybookJob.cs` and `MediaAnalysisExecutor.cs` (e.g. non-generic `IPlaybookJobRunner` / `IMediaUnderstandRunner` interface implemented on a generic registration wrapper instantiated at typed configuration time, or `RuntimeFeature.IsDynamicCodeSupported` guard where reflection-discovered).
  2. Set `$knownHazards = @()` in `scripts/aot-lint.ps1` so **zero** hazard warnings remain, and record the completion note in `ARCH-0150`.
  3. Delete the 5 redundant `*ReflectiveGenericGuardSpec.cs` files (`aot-lint.ps1` runs in Leg `F` of `green-ratchet.ps1` and scans all 2,765+ `src/` files in one place).

---

## Track V2 — AI Pipeline Middleware, Reasoning Ergonomics & Election Diagnostics (`AI-0048`)

**Goal:** Close Frontier dogfood `#8`, `#9b`, `#18`, `#29`, and `#44` with clean, idiomatic Koan AI primitives.

### `WP-V2a` — `IAiMiddleware` Seam, Portable `Effort`/`ThinkingBudget`, Election Facts & Strict `InMemoryAi`
- **Owns:**
  - `docs/decisions/AI-0048-ai-pipeline-middleware-reasoning-options-and-capability-election-facts.md` (new, `status: current`), `docs/decisions/index.md`, `docs/decisions/toc.yml`
  - `src/Koan.AI.Contracts/**`
  - `src/Koan.AI/**`
  - `tests/Suites/AI/Unit/Koan.Tests.AI.Unit/**`
- **Delivers:**
  1. **ADR `AI-0048`** (`type: ARCHITECTURE`, `domain: ai`, `status: current`), registered in `index.md` and `toc.yml`.
  2. **Dogfood `#8` (`IAiMiddleware`):** Public `IAiMiddleware` interface (intercepting chat, streaming, embedding, and structured calls around `IAiPipeline`) + `services.AddAiMiddleware<TMiddleware>()` extension in `Koan.AI`, composed deterministically around the inner pipeline without displacing built-in budget/cache/telemetry stages.
  3. **Dogfood `#9b` (Contracts & Forwarding):** Add `AiReasoningEffort` enum (`Minimal`, `Low`, `Medium`, `High`, `Max`) and `init` properties `AiReasoningEffort? Effort { get; init; }` + `int? ThinkingBudgetTokens { get; init; }` on `ChatOptions` and `AiPromptOptions`, forwarded in `Ai.BuildChatRequest`.
  4. **Dogfood `#29` (Startup Election Visibility):** Emit one concise `KoanLog.BootInfo` line and `IKoanRuntimeFacts` entries (`ai.elected.chat`, `ai.elected.embed`, `ai.elected.judge`) naming the winning source/provider and priority at startup when `Koan.AI` boots.
  5. **Dogfood `#44` (`InMemoryAiAdapter` Strict Schema Mode):** Add `StrictSchemaStubs` option (`bool`, opt-in via `AddInMemoryAi(o => o.StrictSchemaStubs = true)` or `InMemoryAi.RequireSchemaStubs()`) that throws a clear `InvalidOperationException` naming the target schema/type immediately when a structured `ResponseSchema` call has no matching stub, instead of returning `"inmemory: ..."` text that fails JSON parsing after repair retries.
  6. One concise unit spec file `AiMiddlewareAndReasoningOptionsSpec.cs` covering `#8`, `#9b` forwarding, `#29` facts, and `#44`.

### `WP-V2b` — Hosted Connector Mapping (`Anthropic`, `OpenAI`, `Gemini`) & Sampling Omission
- **Owns:**
  - `src/Connectors/AI/Anthropic/**`
  - `src/Connectors/AI/OpenAI/**`
  - `src/Connectors/AI/Gemini/**`
  - `tests/Suites/AI/Connectors/**`
- **Delivers:**
  1. **Dogfood `#9b` + `#18` (`Anthropic`):** Map `ThinkingBudgetTokens` / `Effort` to Anthropic's documented `thinking` (`{ type: "enabled", budget_tokens: ... }` / `output_config.effort`) wire fields, and omit `temperature` / `top_p` when thinking is active or when targeting `claude-*-4-6` models unless explicitly required by non-thinking mode (preventing Anthropic `400` rejections).
  2. **Dogfood `#9b` + `#18` (`OpenAI` & `Gemini`):** Map `Effort` to `reasoning_effort` on OpenAI reasoning models (`o1*`, `o3*`, `o4*`, `gpt-5*`) while omitting unsupported `temperature` / `top_p` on `o1`/`o3`/`o4` reasoning families; map `ThinkingBudgetTokens` / `Effort` to `generationConfig.thinkingConfig` on Gemini `2.5+` / `3+` models.
  3. Extend wire loopback specs in `Koan.AI.Connector.{Anthropic,OpenAI,Gemini}.Tests` (`2–3` facts per connector verifying wire JSON payload and `temperature`/`top_p` omission).

---

## Track V3 — Versioned Write Safety, Partition Ergonomics & Bulk Bootstrap Import (`DATA-0185`)

**Goal:** Close Frontier dogfood `#17`, `#24`, `#26`, `#32`, `#38`, `#43`, and `#46` across `Koan.Data.Core`.

### `WP-V3a` — `MutateOrInsert`, Unversioned `Mutate` Diagnostic, `Data.Import` & Batched `UpsertMany` Priors
- **Owns:**
  - `docs/decisions/DATA-0185-version-fenced-moves-subpartitions-and-exact-bootstrap-import.md` (new, `status: current`), `docs/decisions/index.md`, `docs/decisions/toc.yml`
  - `src/Koan.Data.Core/Data.cs`
  - `src/Koan.Data.Core/Model/EntityModelExtensions.cs` (or new `EntityImportExtensions.cs` if cleaner)
  - `src/Koan.Data.Core/Pipeline/Interceptors/EntityInterceptorPipeline.Mutations.cs`
- **Delivers:**
  1. **ADR `DATA-0185`** (`type: ARCHITECTURE`, `domain: data`, `status: current`), registered in `index.md` and `toc.yml`.
  2. **Dogfood `#43` & `#17` (`MutateOrInsert` + Diagnostic):**
     - Add `Data<TEntity, TKey>.MutateOrInsert(TKey id, Func<TKey, TEntity> seed, Action<TEntity> mutate, CancellationToken ct = default)` (plus `string? partition` overload and `Entity` static convenience forwarding): inserts `seed(id)` via `Insert` (`InsertOnly` / conflict-aware) when absent and retries `Mutate` on concurrent insert race.
     - Emit a once-per-entity-type `KoanLog` warning when `Mutate` executes on an entity without `[Version]` over a repository without held transactions.
     - Document and support `Insert` (`TEntity.Insert()`) as the strict insert-if-absent primitive for `[Version]` entities (`#17`).
  3. **Dogfood `#38` (Bootstrap `Import` + Batched `UpsertMany` Priors):**
     - Expose public `Data<TEntity, TKey>.Import(IEnumerable<TEntity> items, CancellationToken ct = default)` and `Import(IEnumerable<TEntity> items, string? partition, CancellationToken ct = default)` (plus `TEntity.Import(...)`) that persists batches under `TransferFidelityScope.Exact` (preserving pre-computed lifecycle states, timestamps, and versions for brownfield/harvester imports while still enforcing schema readiness, validation, and read-only storage guards).
     - In `EntityInterceptorPipeline.Mutations.cs` (`UpsertMany`, `:627-633`), prefetch existing rows for the batch in **one** `ReadMany` (`GetMany`) dictionary lookup before the `Lifecycle.BeginUpsert` loop instead of issuing N individual `ReadPrior` queries!
  4. **Dogfood `#46` (Conditional / Guarded `Mutate`):**
     - Add conditional `EntityMutator.SetIfDifferent(member, value)` and a guarded `Mutate` predicate so conditional watermark bumps do not require a separate read followed by an unconditional `Mutate`.

### `WP-V3b` — `EntityContext.SubPartition`, Unified `""` Base Partition & Version-Fenced `Data.Move`
- **Owns:**
  - `src/Koan.Data.Core/EntityContext.cs`
  - `src/Koan.Data.Core/Scope/**`
  - `src/Koan.Data.Core/Transfers/MoveTransferBuilder.cs` (and `src/Koan.Data.Core/Transfers/**`)
  - `tests/Suites/Data/Core/Koan.Tests.Data.Core/**`
- **Delivers:**
  1. **Dogfood `#24` (`EntityContext.SubPartition`):** Add `EntityContext.SubPartition(string segment)` composing `"{current}/{segment}"` when an ambient non-empty partition is active and `"{segment}"` at base scope (validating segment characters cleanly).
  2. **Dogfood `#26` (Unified `""` Base Partition):** Ensure passing `partition: ""` explicitly addresses the unpartitioned base container consistently across `EntityContext.Partition("")`, `Data<T,K>` read/write/remove/mutate overloads, and `MoveTransferBuilder` (`FromPartition("")` / `ToPartition("")`), overriding any ambient partition instead of inheriting it.
  3. **Dogfood `#32` (Version-Fenced `Data.Move`):** When moving `[Version]` entities across partitions (`MoveTransferBuilder`), add `.GuardVersions()` (and honor `[Version]` fencing): if destination already holds a row with `dest.Version >= source.Version`, skip overwriting destination and record/resolve cleanly; delete the source row via `ConditionalDeleteAsync` guarded on `Version == observedSourceVersion` when supported so concurrent `Mutate`s on the source row are never silently erased!
  4. Two concise specs in `Koan.Tests.Data.Core`: `BootstrapImportAndMutateOrInsertSpec.cs` and `VersionFencedMoveAndSubPartitionSpec.cs`.

---

## Track V4 — Dynamic Metabag Filtering, Brownfield `Columns` & Jobs/Logging Polish

**Goal:** Close Frontier dogfood `#13`, `#27`, `#30`, `#36`, `#37`, `#39`, `#40`, `#42`, and `#45`.

### `WP-V4a` — Dictionary Metabag Paths (`#13`) & Brownfield `Columns` Polish (`#36`, `#37`, `#45`)
- **Owns:**
  - `src/Koan.Data.Abstractions/Filtering/**`
  - `src/Koan.Data.Relational/Mapping/RelationalColumnsMapping.cs`
  - `src/Koan.Data.Relational/Execution/RelationalRepositoryBase.cs` (or wherever `partition-unsupported` is checked in `src/Koan.Data.Relational/**`)
  - `tests/Suites/Data/Relational/**`, `tests/Suites/Data/Connector.Sqlite/**`
- **Delivers:**
  1. **Dogfood `#13` (Dictionary / Metabag Filtering):**
     - Add `Filter.Path(string dottedPath, FilterOperator op, object? value)` (plus convenience `Filter.PathEq(string dottedPath, object? value)`) on `Filter`, and teach `LinqFilterCompiler` + `FieldPathResolver` to lower `IDictionary<string, T>` / `IReadOnlyDictionary<string, T>` string-literal indexer expressions (`x => x.Metadata["tier"] == "gold"`) into nested `FieldPath` segments so SQLite/DuckDB/Postgres JSON paths and Mongo/InMemory evaluate them natively!
  2. **Dogfood `#36` & `#45` (`Schema.Investigate` Polish):**
     - In `RelationalColumnsMapping.cs` (`:491-525`), after emitting `composite-key`, still check whether the entity's `[Key]`/`Id` property bound a non-primary column and emit `key-not-primary` so nothing is hidden; on `column-unmapped` Info findings, omit `"inserts are refused"` when `effectiveReadOnly` is `true`.
  3. **Dogfood `#37` (Inherited Ambient Partition on `Columns`):**
     - In `RelationalRepositoryBase`, when `Layout == StorageLayout.Columns` (or `StorageLifecycle == External`), ignore an *ambient* `EntityContext.Current?.Partition` if the storage naming convention does not parameterize `{partition}` (only refuse when a caller explicitly targets a partition on a single-table `Columns` entity via explicit `Move`/`Partition` table override or document clearly; verify existing `T3a` `Columns` partition refusal tests in `Koan.Data.Relational.Tests` & `Connector.Sqlite.Tests` first so no `DATA-0183` contract test regresses — if `T3a` pins `EntityContext.Partition("t1")` throwing `partition-unsupported` on `Columns`, provide `StorageAttribute.IgnoreAmbientPartition` or document `EntityContext.Partition("")` from `V3b`!).

### `WP-V4b` — Bulk Async Embedding, `Koan.Jobs` Config/Namespace & Logging Posture (`#27`, `#30`, `#39`, `#40`, `#42`)
- **Owns:**
  - `src/Koan.Core/ServiceCollectionExtensions.cs` (logging filter posture only)
  - `src/Koan.Data.Core/ServiceCollectionExtensions.cs`, `src/Koan.Data.Core/Transactions/TransactionCoordinator.cs`
  - `src/Koan.Jobs/**`, `src/Koan.Jobs/build/**` (if `.props` exists)
  - `src/Koan.Data.AI/**`
  - `tests/Suites/Jobs/Koan.Jobs.Tests/**`, `tests/Suites/Data/AI/Koan.Data.AI.Tests/**`
- **Delivers:**
  1. **Dogfood `#30` & `#39` (`Koan.Data.AI` Bulk & Worker Decoupling):**
     - Decouple `Koan:Data:AI:EmbeddingWorker:Enabled=false` so disabling the in-process polling worker still submits `EmbedJob` records through `IJobCoordinator` (instead of bypassing `IJobCoordinator`).
     - In bulk `UpsertMany` `AfterUpsert`, run every persisted entity's embedding enqueue without aborting the remaining rows on a single failure (aggregating any exceptions into `AggregateException` after the loop) and coalesce/batch ledger writes where supported.
  2. **Dogfood `#27` & `#42` (`Koan.Jobs`):**
     - Bind `IConfiguration.GetSection("Koan:Jobs")` onto `JobsOptions` in `JobsModule` and honor `Koan:BackgroundServices:Enabled=false` in the Jobs hosted worker.
     - Add forwarding `.Job` / `.Jobs` C# extension declarations in `namespace Koan.Jobs` (or `global using` in `Sylin.Koan.Jobs` build transitive `.props` — verify zero ambiguity when both `using Koan.Jobs;` and `using Koan.Data.Core.Model;` are in scope!).
  3. **Dogfood `#40` (Logging Posture):**
     - Respect explicit `Logging:LogLevel:*` keys from supplied `IConfiguration` in `StartKoan` / `KoanLoggerFilterOptionsConfigure` instead of overriding caller-configured filters, and downgrade per-operation emulated `Mutate` transaction logs in `TransactionCoordinator.cs:712-715` from `LogInformation` to `LogDebug`.

---

## Track V5 — External Source-Consumer Bundle & Unmanifested Module Diagnostics

**Goal:** Close Frontier dogfood `#4` and `#21` so external projects building against a Koan source checkout (`-p:KoanRoot=...`) get 1-line parity with NuGet package consumers.

### `WP-V5a` — `build/Koan.SourceConsumer.{props,targets}` & Boot Warning
- **Owns:**
  - `build/Koan.SourceConsumer.props` (new)
  - `build/Koan.SourceConsumer.targets` (new)
  - `src/Koan.Core/Hosting/Registry/RegistryManifestLoader.cs`
  - `tests/Suites/Core/Koan.Core.Tests/**`
- **Delivers:**
  1. **`build/Koan.SourceConsumer.props` & `.targets` (`#4`):** Reusable MSBuild imports parameterized by `$(KoanRoot)` that wire `Sylin.Koan.Core.targets` (no `Sylin.Koan.Core.props` exists; see `BUILD-0076`) and the `Koan.Core.Registry.Generators` analyzer automatically for external `ProjectReference` consumers.
  2. **Unmanifested `KoanModule` Diagnostic (`#21`):** In `RegistryManifestLoader.PopulateFromAssembly`, when a `KoanModule` is discovered at runtime via reflection on an assembly that lacks `[AssemblyMetadata("Koan.SkipRuntimeModuleDiscovery", "true")]` (meaning the source generator did not run on that assembly), emit a once-per-assembly `KoanLog.BootWarning` naming the assembly and pointing to `Sylin.Koan.Core` / `build/Koan.SourceConsumer.targets`.

### `WP-V5b` — Contributor Source-Consumption Guide & Final `v2.2` Certification Docs
- **Owns:**
  - `docs/guides/source-consumption.md` (new), `docs/guides/toc.yml`
  - `docs/initiatives/koan-v2-2/PROGRESS.md`
- **Delivers:**
  1. Author `docs/guides/source-consumption.md` (with valid frontmatter, registered in `docs/guides/toc.yml`) covering `Koan.SourceConsumer.props`/`.targets`, `-p:KoanRoot` isolated snapshot builds during concurrent framework development, and avoiding `dotnet sln add` transitive project bloat.
  2. Record final `v2.2` Epic certification metrics in `docs/initiatives/koan-v2-2/PROGRESS.md`.
