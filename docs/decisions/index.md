# Architectural & Technical Decisions

This index aggregates accepted and proposed decision records. Each ADR is:

- Stable once marked Accepted
- Superseded only via an explicit Supersedes / Superseded-By chain
- Focused on one concern (single-responsibility guidance)

Refer to `toc.yml` for categorized navigation. Use the template (`AAAA-0000`) for new ADRs.

## Cross-Repo Stack Canon (STACK)

Decisions that bind all three Sylin sibling repos (Koi, Zen Garden, Koan). Authored once and copied verbatim into each repo's decision directory — edits must propagate to all three.

| ID | Title | Status | Scope |
|----|-------|--------|-------|
| STACK-0001 | [The Sylin stack — layering, contracts, and trust topology](STACK-0001-sylin-stack-canon.md) | Accepted (2026-06-13) | Koi → Zen Garden → Koan layering law, contract types per seam, trust topology, mission canon (ten decisions) |

## AI Lifecycle Expansion (AI-0022 – AI-0030)

Vision and capability expansion for Koan.AI: model catalog, compute fabric, prompt primitive, chain composition, media analysis, training, evaluation, and review queues.

| ID | Title | Status | Depends On |
|----|-------|--------|------------|
| AI-0022 | [Unified AI Lifecycle — Vision](AI-0022-unified-ai-lifecycle-vision.md) | Proposed | — |
| AI-0023 | [Model Catalog and Lifecycle](AI-0023-model-catalog-and-lifecycle.md) | Proposed | AI-0022 |
| AI-0024 | [Compute Fabric](AI-0024-compute-fabric.md) | Proposed | AI-0023 |
| AI-0025 | [Prompt Primitive](AI-0025-prompt-primitive.md) | Proposed | AI-0022 |
| AI-0026 | [Chain Composition](AI-0026-chain-composition.md) | Proposed | AI-0025 |
| AI-0027 | [Media Analysis Attribute](AI-0027-media-analysis-attribute.md) | Proposed | AI-0023, MEDIA-0001 |
| AI-0028 | [Training and Dataset](AI-0028-training-and-dataset.md) | Proposed | AI-0023, AI-0024 |
| AI-0029 | [Eval and Gates](AI-0029-eval-and-gates.md) | Proposed | AI-0023, AI-0028 |
| AI-0030 | [Review Queues](AI-0030-review-queues.md) | Proposed | AI-0028 |
| AI-0031 | [Entity-Aware Agents](AI-0031-entity-aware-agents.md) | Proposed | AI-0026, AI-0014 |

## Media Pillar (MEDIA-0001 – MEDIA-0010)

Storage, variant routing, transform pipeline, and the recipe-based rendering surface.

| ID | Title | Status | Depends On / Supersedes |
|----|-------|--------|-------------------------|
| MEDIA-0001 | [Media pillar baseline and storage integration](MEDIA-0001-media-pillar-baseline-and-storage-integration.md) | Accepted | — |
| MEDIA-0002 | [S6 Social Creator sample and htmx UI](MEDIA-0002-s6-social-creator-and-htmx-ui.md) | Accepted | MEDIA-0001 |
| MEDIA-0003 | [Variant routing, automatic transforms, and canonical signature](MEDIA-0003-media-variant-routing-and-transforms.md) | Accepted | MEDIA-0001 |
| MEDIA-0004 | [Recipe pipeline, format-preserving transforms, and overlay composition](MEDIA-0004-recipe-pipeline.md) | Proposed | Extends MEDIA-0003; supersedes DX-0047 encoding policy |
| MEDIA-0010 | [The media engine runs on SkiaSharp](MEDIA-0010-media-engine-on-skiasharp.md) | Accepted | Amends MEDIA-0004, MEDIA-0006, MEDIA-0008, MEDIA-0009 |

## Recent Archival / Streamlining Decisions

| ID | Title | Intent |
|----|-------|--------|
| ARCH-0062 | S8 legacy snapshot removal and sample streamline | Removed obsolete duplicate S8 snapshot; clarified single active sample path. |

## Product Constitution and Entity Language

| ID | Title | Status | Scope |
|----|-------|--------|-------|
| ARCH-0105 | [Koan product constitution and proposal decision test](ARCH-0105-product-constitution.md) | Accepted | Durable product principles, meaningful-step definition, evidence boundary, and proposal decision test |
| ARCH-0106 | [Entity language admission, facets, and responsibility boundaries](ARCH-0106-entity-semantics-contract.md) | Accepted | Entity admission test, C# 14 module facets, context/lifecycle boundaries, and migration rules |
| ARCH-0113 | [Entity capability lifting and the Communication boundary](ARCH-0113-entity-capability-communication.md) | Accepted | Lifecycle/Events/Transport separation, scalar/set/stream law, Core context ownership, and greenfield rebuild map |
| ARCH-0114 | [Layered capability activation](ARCH-0114-layered-capability-activation.md) | Accepted | Inert declaration, Reference = Intent activation, concern-owned election, adapter interpretation, and inspectable outcomes |
| ARCH-0115 | [Semantic Application Model and typed contribution compilation](ARCH-0115-semantic-contribution-compilation.md) | Accepted | Business-to-code design input, specificity cascade, typed contribution compiler, immutable host plans, and truthful projections |
| ARCH-0116 | [One module lifecycle](ARCH-0116-one-module-lifecycle.md) | Accepted | One retained `KoanModule` per implementation assembly; standard identity, isolated contracts, and no legacy or reference-metadata bridge |
| ARCH-0117 | [Safe connector telemetry by construction](ARCH-0117-safe-connector-telemetry.md) | Accepted | One credential grammar and structured log boundary; shared configuration/discovery narration; no application ceremony or global logger interception |
| ARCH-0118 | [Evidence-derived product surface](ARCH-0118-evidence-derived-product-surface.md) | Accepted | Standard project facts plus one irreducible claims input compile every human, agent, and release projection |
| ARCH-0120 | [Value-led promotion to the Koan 0.20 surface](ARCH-0120-terminal-package-maturity.md) | Accepted | Product intent selects meaningful public families; provider, consumer, dependency, and API evidence promote them with no second maturity or admission subsystem |
| ARCH-0121 | [Claim-scoped validation and a cheap main boundary](ARCH-0121-claim-scoped-validation.md) | Accepted in part | Claim-owned evidence and cheap PR coherence remain; ARCH-0124 replaces its release boundary |
| ARCH-0122 | [Dogfood-derived runtime control and deterministic test seams](ARCH-0122-dogfood-runtime-and-test-seams.md) | Accepted | Exact SSE intent, AI source lifecycle and inspection, public deterministic Jobs testing, and concise agent workflow |
| ARCH-0124 | [One stable release train for all active packages](ARCH-0124-single-package-release-train.md) | Accepted in part | Complete active inventory, explicit tag, and certify-once artifact handoff remain; ARCH-0125 replaces its single version authority |
| ARCH-0125 | [Each package owns its version on one shared compatibility train](ARCH-0125-per-project-package-versions.md) | Accepted | Project-local version ownership, a per-package version manifest, and publication that skips unchanged packages |
| ARCH-0126 | [A process-global resource is owned by a process-derived fact](ARCH-0126-process-global-resource-ownership.md) | Accepted | Standard output ownership resolved from the process before composition; capabilities observe it rather than claim it |
| ARCH-0127 | [Connector fleet strategy — capability without infrastructure](ARCH-0127-connector-fleet-strategy.md) | Accepted | Connectors ranked by capability added per unit of infrastructure imposed; a connector without an existing conformance oracle is not delegable |
| ARCH-0128 | [Environment posture is a named decision, not a boolean read](ARCH-0128-environment-posture-is-a-named-decision.md) | Accepted | Capabilities gate on a named decision (`KoanEnv.Gate`), not on `IsDevelopment`/`IsProduction`; Production is the gate and consent is the unlock, except where nothing may unlock |
| DATA-0113 | [Bulk reads use the strongest strategy the provider supports](DATA-0113-bulk-reads-use-the-strongest-strategy.md) | Accepted | Bulk-consumer source reads have one owner; amends only the consumer-inheritance clauses of DATA-0107 and DATA-0108 |
| ARCH-0132 | [A registry separates a declaration from an inference](ARCH-0132-a-registry-separates-declaration-from-inference.md) | Accepted | A guess is returned, never registered; the derivation taxonomy for process-global state |
| DATA-0121 | [Which schema drift the framework repairs](DATA-0121-repairable-schema-drift.md) | Accepted | A projected column, and only a projected column, is rebuilt under existing DDL consent |
| DATA-0122 | [Adapters classify a failure, the framework decides what it earns](DATA-0122-adapters-classify-failures-the-framework-decides.md) | Accepted | Classification by code never message; commit outcome gates retry; the caller asserts idempotency |
| BUILD-0073 | [Compatibility posture before announcement](BUILD-0073-compatibility-posture-before-announcement.md) | Accepted | Amended by BUILD-0074; baseline validation off until announcement, with a named reversal |
| BUILD-0074 | [Advance the Koan release train to 2.0](BUILD-0074-advance-release-train-to-2-0.md) | Accepted | Amended by BUILD-0075; advances compatibility train and `KoanTrainBaselineVersion` from `1.0` to `2.0` (`[2.0.x, 3.0.0)`) |
| BUILD-0075 | [Stateless NuGet-provenance per-package releases](BUILD-0075-stateless-provenance-per-package-releases.md) | Accepted | Retires per-project `version.json`, `dependency-versions.json`, `nbgv`, and `stamp-dependents` in favor of `ReleasePlanner` + `package-versions.g.props` |
| BUILD-0076 | [Ship a Koan.SourceConsumer MSBuild bundle with a KoanReference item, and warn when a KoanModule is discovered without the registry generator](BUILD-0076-source-consumer-bundle-and-unmanifested-module-warning.md) | Accepted | `build/Koan.SourceConsumer.{props,targets}`, `<KoanReference>` maps to ProjectReference or `Sylin.*` PackageReference, item-function fix for #49, `registry.manifest.fallback` boot warning (v2.2 V5) |

## Greenfield Waves 1–8 (Entity, Compile-Time Shapes, Web/MCP, AI, Providers)

| ID | Title | Status | Scope |
|----|-------|--------|-------|
| DATA-0172 | [Retire CRTP Entity<TEntity> in favor of plain Entity, Entity<TKey>, and C# 14 extension members](DATA-0172-retire-crtp-entity-of-t-for-plain-entity-and-csharp-14-extensions.md) | Accepted | Plain `Entity`, `MediaEntity`, `StorageEntity`, `CanonEntity`, `Entity<TKey>`, `IConfiguredEntity`, C# 14 `extension<TEntity>(TEntity)` members, and `EntityShape<TEntity>` dispatch |
| ARCH-0147 | [Compile-time EntityShape<T>, AiWorkRegistry, Roslyn analyzers KOAN001-KOAN009, and NativeAOT readiness](ARCH-0147-compile-time-shapes-analyzers-and-nativeaot-readiness.md) | Accepted | Compiled entity/AI shapes, `KOAN001`–`KOAN009` build-time analyzers, and NativeAOT single-binary readiness |
| WEB-0092 | [Four-tier single-generic entity controllers, unified [StreamChanges] SSE discovery, and governed [Mcp] verbs](WEB-0092-four-tier-single-generic-entity-controllers-and-governed-mcp-verbs.md) | Accepted | `EntityReadController<T>` / `EntityWriteController<T>` / `EntityBulkController<T>` / `EntityController<T>`, unified `[StreamChanges]`, and governed `[Mcp]` verbs |
| AI-0043 | [Declarative AI work verbs, Ai static facade, AiShape<T>, and System-1/System-2 Judge cascade](AI-0043-declarative-ai-work-verbs-and-system1-system2-judge-cascade.md) | Accepted | `Ai` facade, `IAiWork<TIn, TOut>`, `Understand<T>`, `AiJudge`/`Verify` System-1 `Onnx` to System-2 cascade, `AiImage`/`AiSpeech`, `AiAgent`, `AiPlaybook`, `[AiCache]`, and `StreamAiTrace` |
| AI-0044 | [Dual Cloud HTTP and sandboxed subscription CLI AI adapters with zero-token discovery and host-tool bridging](AI-0044-dual-cloud-and-subscription-cli-adapters-with-sandboxed-attachments.md) | Accepted | `CliAdapterBase` (`openai-cli`, `anthropic-cli`, `gemini-cli`), `CliExecutableResolver`, `CliReadinessProbe`, `CliAttachmentSandbox`, `HostToolBridgeSystemDirective`, `/ai/sources`, and `Ai.Sources` |
| ARCH-0148 | [Universal Koan:Providers configuration switchboard and capability-aware per-verb AI routing](ARCH-0148-universal-koan-providers-switchboard-and-per-verb-routing.md) | Accepted | `Koan:Providers` cross-pillar switchboard, capability-namespaced AI overrides, and capability-aware fallback |

## Core Spine Realignment Waves 9–14 (2.0 Pre-Publication)

| ID | Title | Status | Scope |
|----|-------|--------|-------|
| ARCH-0149 | [Emit compile-time GeneratedEntityShape descriptors via RegistrySourceGenerator, replace string-matched traits with IEntityTraitAttribute, and add KOAN010-KOAN013](ARCH-0149-compile-time-entity-shape-registry-and-koan010-koan013.md) | Accepted | `EntityShapeRegistry`, `GeneratedEntityShapeSpec<TEntity>`, `IEntityTraitAttribute`, and `KOAN010`–`KOAN013` |
| SEC-0041 | [Root field sensitivity in [Privileged] with orthogonal encryption and WirePolicy enforcement across REST, SSE, MCP, AI, Vector, and Canon](SEC-0041-privileged-field-policy-hierarchy-and-wire-redaction.md) | Accepted | `PrivilegedAttribute`, `WirePolicy`, `FieldPolicy`, REST `[Secret]` write-only protection, and runtime `[AllowClassifiedAi]` |
| DATA-0173 | [Fold field hygiene into Data.Core write stamps, honor [IgnoreStorage] in JSON documents, add [Unique] 409 refusals, and unify multi-field validation](DATA-0173-core-hygiene-stamps-unique-refusals-and-unified-validation.md) | Accepted | In-place `HygieneWriteStamp` (retiring `Sylin.Koan.Data.Hygiene`), JSON `[IgnoreStorage]` exclusion, `[Unique]` `409 Conflict` refusals, and multi-field `ValidationAttribute` + `Lifecycle.Rule` |
| DATA-0174 | [Introduce composable awaitable EntityScope<T> via Entity.Where(...) and lift bounded semantic deletion to string, Guid, int, and long keys](DATA-0174-composable-entity-scope-where-and-multi-key-bounded-remove.md) | Accepted | `EntityScope<TEntity>`, `TEntity.Where(...)`, `TEntity.InPartition(...)`, `.First()`, `.Count`, `.Page()`, `.Stream()`, and multi-key bounded `.Remove()` |
| DATA-0175 | [Replace [Lexical] and Entity.Lexical with [Searchable] and progressive composable Entity.Search(...)](DATA-0175-searchable-attribute-and-progressive-composable-entity-search.md) | Accepted | `SearchableAttribute`, non-blocking writes across all stores, 3-tier `hybrid`/`native-fts`/`portable-filter` search, and auto REST `/search` + MCP `{entity}_search` |
| DATA-0176 | [Introduce generic [Parent<TParent>] with OnDelete policies, cross-TKey relationship coercion, selective ?with= expansion, and universal [Ttl] / [ExpiresAfter]](DATA-0176-generic-parent-delete-behaviors-cross-key-edges-and-universal-ttl.md) | Accepted | `[Parent<TParent>(OnDelete = ...)]`, cross-`TKey` edges, selective `?with=` / `.Include(...)`, and portable `[Ttl]` + `[ExpiresAfter]` read-filter & purge sweep |
| SEC-0042 | [Enforce EntityAccess<T> and row-level read/write constraints uniformly across MCP domain verbs, Analytics, Vector search, SSE delete streams, and [Writes] inputs](SEC-0042-cross-surface-entity-access-parity-across-mcp-analytics-vector-and-sse.md) | Accepted | Cross-surface `EntityAccess<T>` parity on MCP domain verbs, Analytics, pre-TopK Vector search, SSE deletes, and `[Writes]` model binding |
| DATA-0177 | [Introduce EntityContext.Atomic, portable commands, auto-projected [Command] REST/MCP endpoints with Idempotency-Key, typed Entity.Mutate, and [SoftDelete]/[Version] hardening](DATA-0177-entity-context-atomic-portable-commands-auto-command-endpoints-and-mutate.md) | Accepted | `EntityContext.Atomic`, `IPortableCommand<T>` / `SendPortable`, `[Command]` REST/MCP + `Idempotency-Key`, `Entity.Mutate`, and `[SoftDelete]`/`[Version]` hardening |
| DATA-0178 | [Introduce Lifecycle.States declarative state machines with auto-projected REST and MCP transition verbs, commit-safe .Emits and .Enqueue bridges, and retire EntityModerationController](DATA-0178-declarative-entity-state-machine-auto-rest-mcp-verbs-and-commit-safe-bridges.md) | Accepted | `Lifecycle.States`, `TEntity.States`, `.Transition(...)`, commit-safe `.Emits` & `.Enqueue`, auto REST & MCP transition verbs, and retiring `EntityModerationController` |
| AI-0045 | [Introduce Entity.Schedule.Every(...) recurring sweeps and composable Step(...) pipelines across AiPlaybook and JobContext](AI-0045-entity-schedules-and-composable-playbook-and-job-step-pipelines.md) | Accepted | `TEntity.Schedule.Every(...)`, `AmbientStepBridge`, `AiPlaybook.Step(...)`, and `JobContext.Step(...)` |
| STOR-0012 | [Introduce owned BlobRef and MediaRef value-object properties, post-commit blob and derivation garbage collection, presign-or-route URL fallback, and multi-source /media routing](STOR-0012-owned-blobref-mediaref-auto-gc-and-multisource-media-routing.md) | Accepted | `BlobRef`, `MediaRef`, `IEntityLifecycleContributor` post-commit blob/derivation GC, `TryPresignRead`, and multi-source `/media` |
| STOR-0013 | [Prove the S3 connector against a signature-verifying wire oracle and the AWS Emulator, sign presigned URLs locally, and adopt a running local emulator outside Production](STOR-0013-aws-emulator-conformance-and-local-discovery-for-s3.md) | Accepted | `S3StorageProvider` local SigV4 presign, `AutoCreateBuckets`, `CaCertificatePath`, gated `S3EmulatorAdoption`, `AwsEmulatorFixture`, and the S3 wire oracle |
| WEB-0093 | [Project exact OpenAPI 3.1 request, response, field-policy, state-transition, and Problem schemas across EntityController and [Command] endpoints](WEB-0093-truthful-openapi-3-1-entity-and-command-schemas.md) | Accepted | `EntityOperationOpenApiTransformer` and `EntitySchemaTransformer` |
| TEST-0003 | [Introduce KoanWebTestHost with TestServer, authenticated principal clients, FakeTimeProvider clock control, and multi-key EntityConformanceSpecs<TEntity, TKey>](TEST-0003-koan-web-test-host-controllable-clock-and-multikey-conformance.md) | Accepted | `KoanWebTestHost`, `FakeTimeProvider` test clock, `.CreateClientAs(...)`, and `EntityConformanceSpecs<TEntity, TKey>` |
| TEST-0004 | [Test tiers - a test runs where the value of what it proves pays for its cost, and a tier is held by project shape](TEST-0004-test-tiers.md) | Accepted | `KoanTestTier`, the `KoanTier` trait, Saturation kit classes, `DeclaredBounds`, `Koan:Data:Relational:MaxParameters` |

## Core Capabilities Waves 15–18 (Search, Projections, Schema Evolution, Durable Steps, Outbox, Live Client & Studio)

| ID | Title | Status | Scope |
|----|-------|--------|-------|
| DATA-0179 | [Centralize framework BM25 search and snippet enrichment in Koan.Data.Core, consolidate FTS dialects in Koan.Data.Relational, add MySQL and MongoDB full-text support, and replace Data.Lexical* with TEntity.SearchIndex](DATA-0179-framework-bm25-search-and-consolidated-fts-dialects.md) | current | `SearchQueryParser`, `Bm25Scorer`, `SearchSnippetBuilder`, `Filter.Or` candidate pushdown, `RelationalRepositoryBase.Lexical` + `IRelationalFullTextDialect`, `MySqlFullTextDialect`, `MongoRepository` `$text`, and `TEntity.SearchIndex` |
| DATA-0180 | [Introduce typed EntityScope<T>.Select<TResult> partial projections and inline scalar aggregates (Exists, Sum, Avg, Min, Max) with relational and MongoDB pushdown](DATA-0180-typed-entity-projections-and-inline-scalar-aggregates.md) | current | `EntityProjectionScope<T, TResult>`, `FieldPolicy` & `FieldAccess` enforcement, `RelationalRepositoryBase` + `MongoRepository` projection & `IAggregateRepository` pushdown, `.Exists()`, and bounded streaming fallback |
| DATA-0181 | [Wire [RenamedFrom] into compile-time shapes, zero-overhead read aliasing, SQL COALESCE translation, and TEntity.Schema.Backfill with live drift facts](DATA-0181-renamedfrom-zero-ceremony-schema-evolution-and-backfill.md) | current | `[RenamedFrom]` in `RegistrySourceGenerator` (`KOAN016`), `EntityJsonSerialization`, `RelationalManagedMapping`, `SqlFilterTranslator` (`COALESCE`), `TEntity.Schema.Backfill`, and `koan.data.schema.*` facts |
| AI-0046 | [Persist crash-resumable Step<TStep> checkpoints in JobRecord and introduce AiPlaybook.RunDurable backed by PlaybookRunRecord](AI-0046-crash-resumable-durable-step-checkpointing-and-run-durable.md) | current | `JobRecord.StepCheckpoints`, `ClaimedRow.Write` replay, `IDurableStepCheckpointSink` in `AmbientStepBridge`, and `AiPlaybook.RunDurable` + `PlaybookRunRecord` |
| AI-0047 | [Certify hosted AI providers in two tiers, give transient failure and failure shape one owner, and add GLM as an OpenAI-dialect provider](AI-0047-dual-tier-frontier-ai-certification-shared-provider-failure-and-glm-preset.md) | current | `AiProviderException`, `Koan:Ai:Retry` transient retry, `Koan.AI.Web` failure Problems, the `glm` provider, hermetic wire suites, and `scripts/verify-ai-live.ps1` |
| DATA-0183 | [Bind Entities to tables Koan did not shape through storage overlays - Columns layout, declared names and encodings, a row converter, read-only storage, and schema investigation](DATA-0183-storage-overlays-columns-layout-read-only-and-schema-investigation.md) | current | `[Storage(Layout, ReadOnly)]`, `StorageLayout`, `EffectiveStoragePolicy`, `[Column]` precedence, `[Stored]` encodings, `EntityRowConverter<TEntity>`, `TEntity.Schema.Investigate`, Columns-source cutover (T3a, T3b) |
| DATA-0182 | [Introduce an entity-backed transactional outbox for .Emits, .EmitsOnRemove, and .Enqueue<TJob> across held database transactions](DATA-0182-entity-backed-transactional-outbox-for-events-and-jobs.md) | current | `KoanOutboxEntry`, `IKoanOutboxHandler`, `OutboxOptions`, `KoanOutboxSweeper` CAS leases, and held-transaction enlistment of `.Emits`, `.EmitsOnRemove`, and `.Enqueue<TJob>` |
| WEB-0094 | [Synthesize zero-build live typed Web/C# entity clients (/_koan/client.mjs, client.d.ts, KoanEntityClient<TEntity>) and unify Development Studio at /_koan](WEB-0094-live-typed-web-client-and-unified-koan-dev-studio.md) | current | Zero-build `/_koan/client.mjs` + `/_koan/client.d.ts`, `KoanEntityClient<TEntity>`, `ETag`/`If-Match`, `Idempotency-Key`, `Problem`, SSE `live()`, and `/_koan` Development Studio |
| WEB-0095 | [Emit a framework-agnostic reactive watch() store (subscribe + getSnapshot) from /_koan/client.mjs for React, Svelte, and Vue single-page frontends](WEB-0095-universal-reactive-watch-store-and-spa-client-ergonomics.md) | current | `watch(params?)` store (`subscribe`, `getSnapshot`, `refresh`, `close`, writable-only `mutateOptimistic`), `KoanWatchSnapshot<T>` / `KoanWatchStore<T>` / `KoanWritableWatchStore<T>`, lazy SSE activation, and React/Svelte/Vue bindings (T6) |
| ARCH-0150 | [Dispatch value-keyed Entities through one static generic root and key-erased EntityShape operations, ban runtime generic closure over keys, and put the AOT floor on a schedule](ARCH-0150-nativeaot-value-key-dispatch-and-scheduled-aot-floor.md) | current | `EntityShapeRegistry.Register<TEntity, TKey>` as the sole `(TEntity, TKey)` root, key-erased `EntityShape` / `EntityOperations<TEntity, TKey>` dispatch, single-generic `TypedEntityEndpointService<TEntity>`, `aot-lint` `MakeGenericMethod`/`MakeGenericType` allowlist, and the `Entity<Guid>` `AotRelational` cell in the PR gate (v2.1 S) |
| ARCH-0151 | [Adapter layers publish tools and specs; a capability is an implemented interface; the framework honours intent, warns when it cannot guarantee, and fails only on what the user marked required](ARCH-0151-adapter-layers-publish-tools-and-specs.md) | Accepted | Direction for every adapter family, not yet implemented: layer chains publish tools and specs; mandates vs capabilities; a capability is an implemented interface (no `Supports*` flags); mechanisms are always honoured, guarantees are pushed down, contributed, or honoured with a warning; `Required` makes an entity unavailable; framework-issued name and literal types; contributors declare inputs and answer every contribution point; one dependency graph and one tiered initialization pipeline |
| ARCH-0152 | [The data kernel hosts every family through one binding and operation contract; an Entity descriptor is a set of pillar facets; one ambient frame ends at the operation entry](ARCH-0152-data-kernel-one-binding-and-pillar-facets.md) | Accepted | Direction for the data spine, not yet implemented: one public binding/operation contract with internal Core implementations (no pillar `InternalsVisibleTo`), per-pillar Entity descriptor facets, one ambient frame at the entry, and capability-as-interface / limit-as-data / policy-as-host |
| ARCH-0153 | [Express each data-plane decision once - a variant is an explicit state machine, scope identity is a value object, facets are pillar compilers, the pipeline is split by reason to change, conformance composes, options and provenance share one schema, naming is a service, and failure translation uses codes](ARCH-0153-data-plane-decisions-expressed-once.md) | Accepted | Direction, not yet implemented: one variant state owner, one `ScopeIdentity`, pillar-compiled facets, four vector application services, composed conformance, one options/provenance schema, naming as a service, and failure by code only |
| DATA-0184 | [Make state transitions compare-and-set on every surface and isolate them on a clone, fence outbox settlement by owner and revision, release the write horizon before post-commit hooks, and make relational DDL replica-safe](DATA-0184-atomic-state-transitions-clone-isolation-and-fenced-outbox-settle.md) | current | Clone-before-prepare transitions, HTTP/MCP `ReplaceIf` CAS (`409`/`412`), owner/revision-fenced `KoanOutboxProcessor` settlement under `CancellationToken.None`, outbox-idempotent `.Enqueue<TJob>`, post-horizon `CompleteUpsert`, and the `IRelationalDdlExecutor` replica-safety rule (v2.1 S) |
| WEB-0096 | [Push a per-request AppHost scope from the outermost Koan.Web middleware so every HTTP request, on Kestrel or TestServer, resolves Entity statics from its own host](WEB-0096-per-request-apphost-scope-middleware.md) | current | Outermost `AppHost.PushScope(ctx.RequestServices)` middleware in `KoanWebStartupFilter`, per-request host isolation across in-process `KoanWebTestHost` replicas (v2.1 S) |
| AI-0048 | [Introduce IAiMiddleware pipeline interception, provider-neutral reasoning options, startup capability election facts, and strict InMemoryAi schema mode](AI-0048-ai-pipeline-middleware-reasoning-options-and-capability-election-facts.md) | current | `IAiMiddleware`, `AddAiMiddleware<T>()`, `AiReasoningEffort`, `ThinkingBudgetTokens`, `ai.elected.*` startup facts & `BootInfo`, and `InMemoryAiBuilder.StrictSchemaStubs` (v2.2 V2) |
| DATA-0185 | [Add MutateOrInsert, conditional Mutate, exact bootstrap Import, batched UpsertMany priors, unified base-partition routing, EntityContext.SubPartition, and version-fenced Move](DATA-0185-version-fenced-moves-subpartitions-and-exact-bootstrap-import.md) | current | `MutateOrInsert`, strict `[Version]` `Insert`, conditional `EntityMutator`, `Data.Import`, batched `UpsertMany` priors, `""` base partition, `EntityContext.SubPartition`, and `.GuardVersions()` `Move` (v2.2 V3) |
| AI-0049 | [Serve Ai.Rerank in-process on CPU from the ONNX connector, with a zero-config bi-encoder default and an optional dedicated cross-encoder](AI-0049-in-process-cpu-rerank-in-the-onnx-connector.md) | current | `Koan:Ai:Onnx:RerankModelPath` / `RerankVocabPath` / `RerankMaxTokens`, rerank-mode precedence (dedicated, then evaluator, then bi-encoder SIMD cosine), stable ties, NaN-safe calibration, `rerankMode` boot log, CPU-only singleton sessions (v2.3) |
| DATA-0186 | [Add leave-one-out disjunctive facet counts (BitsetFacetIndex, FacetDimension, Entity.FacetCounts) and make in-memory string range comparison ordinal](DATA-0186-disjunctive-facet-counts-and-ordinal-string-range-filters.md) | current | `BitsetFacetIndex`, `FacetDimension<TEntity>`, `Data.FacetCounts` / `TEntity.FacetCounts` leave-one-out counts, ordinal `InMemoryFilterEvaluator` string ranges, and SQLite prefix/`CompareOrdinal` range evidence (v2.3) |
| DATA-0187 | [Filter dictionary (metabag) members by path, sharpen Columns investigation, let Columns entities ignore an ambient partition, and complete every row of a lifecycle UpsertMany](DATA-0187-dictionary-path-filters-columns-diagnostics-and-partial-batch-completion.md) | current | `Filter.Path`/`PathEq`, LINQ string-indexer lift, `ResolvedField.DynamicSegments`, relational `NestedPaths = true` (cleared on `Columns`), `RelationalJsonPath` path and literal escaping, composite `key-not-primary`, read-only `column-unmapped` text, `[Storage(IgnoreAmbientPartition)]`, partial `UpsertMany` completion (v2.2 V4) |
| JOBS-0012 | [Bind Koan:Jobs, let a host stop background workers while still submitting, boot read-only web hosts, decouple embedding submission from the embedding worker, and ship the .Job namespace as a global using](JOBS-0012-jobs-configuration-background-toggle-and-read-only-web-boot.md) | current | `Koan:Jobs` binding, `JobsOptions.Enabled`, `Koan:BackgroundServices:Enabled`, worker-gated `jobs-read-only` check, read-only outbox sweeper skip, `EmbeddingWorker:Enabled` no longer bypasses Jobs, `Sylin.Koan.Jobs.targets` global using, configured `Logging:LogLevel` wins (v2.2 V4, #47) |
| WEB-0097 | [Ship weak-ETag conditional GET, Markdown negotiation, Atom/JSONFeed syndication and SVG social cards as static Web helpers, and forward [Command] record filters to the projected action](WEB-0097-conditional-get-markdown-syndication-svg-cards-and-command-filters.md) | current | Static `KoanConditionalGet` (weak `If-None-Match` 304), `KoanContentNegotiation` (`.md` / `text/markdown` with `Vary: Accept`), `KoanSyndication` (Atom 1.0 / JSONFeed 1.1), `SocialCardSvg` (amends WEB-0070), and `[Command]` record `IFilterMetadata` forwarding (dogfood #51) (v2.3) |
| SEC-0043 | [A projection reaches entity data through one admission, issued by the entity gate](SEC-0043-a-projection-is-admitted-by-the-entity-gate.md) | Accepted | `IEntityGate.Admit<T>` returns a refusal or an `Admitted<T>` only the gate constructs; data verbs hang off it; every framework projection moves onto it and its hand-copied ladder is deleted; verb and derived `[Access]` narrow instead of replace |
| SEC-0044 | [A server-owned member is shown on the wire and never bound from it](SEC-0044-a-server-owned-member-is-read-from-the-wire-never-bound.md) | Accepted | `WirePolicy.ServerOwned` and `[ServerOwned]`, enforced by `FieldAccess`; folded for `BlobRef` location, Canon metadata and identity, and any state-machine state member, which then moves only through its transition |
| SEC-0045 | [A classified member needs a realization, is found wherever it is nested, and leaves through one egress policy](SEC-0045-a-classified-member-needs-a-realization-and-one-egress-policy.md) | Accepted | Production refuses to start, and lower environments announce, when an encrypt-at-rest member has no field transform; descriptor-owned nested policy walk; `FieldPolicy.MayLeave(Egress)` asked by wire, agent, index, message and cache egress |
| ARCH-0154 | [Environment posture is a closed vocabulary; an unrecognised or absent name is Production](ARCH-0154-posture-is-a-closed-vocabulary.md) | Superseded by ARCH-0158 | Amends ARCH-0128: `Development`, `Test`, `CI`, `Staging` plus `Koan:Environment:Lower` are the lower environments; anything else, including no name, is Production posture |
| AI-0050 | [A prompt carries who authored it, a source declares what it can reach, and the route is not a wire field](AI-0050-a-prompt-carries-its-author-and-a-source-declares-its-reach.md) | Accepted | Removes `OverrideUrl`/`OverrideProvider` from request types; `AiProfile.Reach` (`Model`, `HostAgent`); `AiConversationContext.Author`; a caller-authored prompt does not elect a host-agent source without consent |
| ARCH-0155 | [What a host exposes, and under which gate, is a composition fact that can be diffed](ARCH-0155-exposure-is-a-composition-fact.md) | Accepted | `AddExposure` composition section in facts and the resolved lock (schema 3); optional checked-in `koan.exposure.json`; open remove announced and consented in Production; `RoutesDeclareAccess` tells application from module by composition |
| ARCH-0157 | [An open remove is warned of at start, in every environment, and never refuses the host](ARCH-0157-an-open-remove-is-warned-of-never-refused.md) | Accepted | Supersedes the Production consent in ARCH-0155 decision 5: one start warning naming each Entity, no consent key, the host always starts |
| ARCH-0158 | [The environment name is the host's; Production is the name Production, and first-run surfaces ship a Development launch profile](ARCH-0158-the-environment-name-is-the-hosts.md) | Accepted | Supersedes ARCH-0154: no closed vocabulary, `Koan:Environment:Lower` removed, a convenience outside Development and Production names the environment it ran in; templates and quickstart ship a Development launch profile |
| ARCH-0159 | [Every path Koan emits is lower case, and one owner answers whether two paths are the same place](ARCH-0159-koan-emitted-paths-are-lower-case.md) | Accepted | `LocalRoute` lower-cases the default location and every segment it places; a configured location is used as written; identity and path comparison follow the platform at that one owner; defaults are `koan.sqlite`, `koan.duckdb`, `.koan/data/active-route.json`; the JSON adapter issues lower-case names |

## Authoring Principles

1. Decision first – lead with the outcome, then rationale.
2. Cite related ADR IDs (avoid re-stating prior rationale).
3. Capture consequences (positive, negative, neutral) explicitly.
4. Prefer removal over indefinite deprecation when safe (reduces cognitive load).
5. Reference = Intent: an application reference activates a module's contribution; repository or
   solution membership alone implies no maturity or support promise.
6. **Precedence points forward.** A decision that is no longer in force must say what took over, in
   front matter *and* in a leading `> **...**` banner — front matter is invisible to someone reading the
   body. Use `superseded_by:` when the decision is fully replaced, `amended_by:` when it still stands and
   a later decision replaces only part of it, and `superseded_by: none` when the capability was removed
   outright. When a newer decision declares `supersedes:`, the older one must point back at it; a
   one-directional link leaves a reader stranded on dead guidance that reads as live.
7. **An ADR id is issued once.** Allocate the next unused number for the domain; never reuse one. If a
   collision has to be repaired, renumber the less-referenced side, keep the old number in `former_id:`,
   and say so in a banner so an older reference is still findable.

`docs-lint` enforces 6 and 7 as errors, so neither can drift back in. It exists because a retired
decision that named no successor was cited as live policy in a shipped ADR (see ARCH-0128).

## Change Workflow (Summary)

1. Draft ADR using template.
2. Add file under `docs/decisions` with next sequential domain prefix & number.
3. Register in `docs/decisions/toc.yml`.
4. Reference from related ADRs if superseding.
5. Validate doc build (link integrity, anchors).

## Tags Recommendation

When removing sizable code surfaces, prefer a lightweight git tag (e.g., `archive/<area>-<date>`) instead of leaving dead code in-tree.

---
This index is intentionally terse. For pillar-specific entry points see root documentation TOC.
