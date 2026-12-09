---
type: ARCHITECTURE
domain: engineering
title: "Deferred Capabilities & Prototype Post-Mortem"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-12-09
framework_version: v1.0.0
validation: 2026-11-27
---

# Deferred Capabilities & Prototype Post-Mortem

Koan's product surface only ships capabilities whose runtime mechanics, security boundaries, and provider contracts are backed and proven end-to-end. During the greenfield v2 architectural pass, several unbacked v1 prototypes, scaffold-only facades, and shelved trees were retired from `HEAD` so the repository carries zero dead weight or misleading APIs.

This document preserves the **core product ideas**, **why the v1 implementations fell short**, and the **architectural criteria required to re-introduce each capability cleanly** once the v2 foundation (`Entity`, `Scope`, `Provides`/`Requires`, STJ unification, and compiled pipelines) is complete.

---

## 1. Autonomous Entity Agents (`Koan.AI.Agents`)

### Original Intent
Let an application spin up a bounded tool-calling loop over its domain Entities in three lines (`Agent.Create().WithTools<Order>().WithSearch<Article>().Run(goal)`), automatically deriving tool schemas and honoring `[Access]` and ambient `Scope`.

### Why v1 Was Retired
- `AgentExecutor` ignored `PlanStrategy`, `MaxTokens`, and `AgentMemory` completely.
- Tool schemas were hand-concatenated into raw system-prompt prose (`Available tools: - order_get...`) instead of structured `Microsoft.Extensions.AI` (`IChatClient`) tool definitions.
- Model tool-call responses were parsed via fragile regex/substring heuristics (`TOOL_CALL: name {json}`), and entity mutations bypassed `Koan.Mcp` / `Koan.Web` authorization gates (`EntityToolGenerator` invoked `Data<,>` directly without principal/access projection).

### Greenfield Re-Entry Design
- Build directly on `Microsoft.Extensions.AI` `FunctionInvokingChatClient` + `AIFunction` descriptors projected from `Koan.Mcp`'s governed `McpEntityRegistry` and `[Tool]` / `[McpTool]` registries so in-process agents obey the **exact same** caller principal, `Scope`, field `[Access]`, and dry-run boundaries as external MCP clients.
- Enforce token, turn, and wall-clock budgets at the `IChatClient` middleware boundary.

---

## 2. Typed AI Chains & RAG Pipelines (`Koan.AI.Orchestration`)

### Original Intent
Provide fluent, composable multi-step AI pipelines (`Chain.Retrieve<Doc>() -> Prompt -> Parse<T>()`) grounded in Koan's `Entity` and `Vector` abstractions with citation tracking and streaming.

### Why v1 Was Retired
- `ChainMemory` was inert scaffold state that never participated in prompt construction or turn history.
- Structured output parsing (`Parse<T>`) relied on unvalidated text extraction rather than JSON Schema response-format enforcement (`ChatResponseFormat.ForJsonSchema`).
- Retrieval steps coupled directly to bespoke prompt string interpolation instead of composing with `Koan.Data.AI` (`Entity.Ai`) and `[Prompt("...")]` / `Ai.Understand<T>`.

### Greenfield Re-Entry Design
- Design as thin, allocation-clean C# async pipelines over `IChatClient` + `JsonSchemaExporter` (`.NET 10` `System.Text.Json`) + `Entity.Ai` hybrid retrieval (`Vector` + `Lexical`), with first-class `Scope` propagation and structured citation receipts.

---

## 3. Model Artifact Lifecycle & Hosted Hub Connectors (`Koan.AI.Models` & `Koan.AI.Connector.HuggingFace`)

### Original Intent
Give local-first applications a uniform catalog and lifecycle API (`Model.Pull`, `Model.Deploy`, `Model.List`) across Ollama, ONNX, llama.cpp, and Hugging Face repositories.

### Why v1 Was Retired
- `ModelService` was a stub facade without durable artifact verification, checksum enforcement, or progress/cancellation lifecycle integration with `Koan.Jobs`.
- `HuggingFaceAdapter` contained an unauthenticated path-traversal vulnerability (`DeleteModelAsync` passed unsanitized `modelId` segments into `Directory.Delete(..., recursive: true)`).

### Greenfield Re-Entry Design
- Model pulls and conversions are long-running, resumable operations that belong on `Koan.Jobs` with SHA-256 manifest verification, strict path containment under a dedicated model cache root, and explicit operator authorization (`Provides`/`Requires` `Trust`).

---

## 4. Human-in-the-Loop Review Queues (`Koan.AI.Review` & `koan-review` Template)

### Original Intent
Turn uncertain AI outputs into durable human approve/reject/edit queues over `IReviewable` Entities (`Review.Queue<Draft>().BelowConfidence(0.85)`).

### Why v1 Was Retired
- `ReviewQueue` stored configuration in process-local memory without hooking into the Data write/lifecycle pipeline (`BeforeUpsert`), HTTP endpoints, or `Canon` parked-record workflows.
- Overlapped conceptually with `Koan.Canon`'s parked-record review queue without sharing storage, audit trails, or operator surfaces.

### Greenfield Re-Entry Design
- Unify human review as a first-class state-machine facet on `Entity.Lifecycle` (or `Koan.Canon` parked-item resolution) so confidence thresholds, reviewer assignment, audit receipts, and HTTP/MCP review actions work for any domain workflow—AI-generated or human-submitted.

---

## 5. AI Evaluation & Drift Gates (`Koan.AI.Eval`)

### Original Intent
Allow CI suites and scheduled jobs to gate deployments or prompts on quantitative quality metrics (`Eval.Gate(...)`) and detect embedding/output drift (`Eval.Drift(...)`).

### Why v1 Was Retired
- Required `IMetricAdapter` in `Koan.AI.Contracts`, which **zero** connectors implemented in-tree—every call threw `NotSupportedException` at runtime unless the consumer wrote a mock adapter.
- Shipped broken documentation claims while providing no working built-in evaluators (exact match, JSON schema conformance, cosine similarity, LLM-as-judge).

### Greenfield Re-Entry Design
- Implement evaluator primitives directly in `Koan.Testing.AI` (or a self-contained `Koan.AI.Eval` built on `IChatClient` + `IEmbeddingGenerator` + deterministic scorers) with zero unimplemented adapter interfaces in `Koan.AI.Contracts`.

---

## 6. Entity Archive Backup & Restore (`Koan.Data.Backup`)

### Original Intent
Provide portable, checksummed archive export and point-in-time restore across Entity stores (`IBackupService`).

### Why v1 Was Retired
- Bypassed `StorageFieldTransformPlan`, exporting `[Classified]` fields either as raw provider ciphertext decoupled from key-custody metadata or failing round-trip re-encryption across tenants.
- Operated outside `Koan.Data.Cutover`'s canonical equivalence verifier and lacked streaming bounded-memory archive readers for large datasets.

### Greenfield Re-Entry Design
- Build portable logical snapshots on top of the unified `Data` interceptor pipeline and `Koan.Storage`, with explicit `[Classified]` envelope re-wrapping / key-scope manifests, streaming tar/zstd chunking, and `Cutover`-grade readback verification.

---

## 7. MCP Sandboxed Code Mode (`Koan.Mcp` `CodeMode` / `Jint`)

### Original Intent
Reduce multi-turn LLM token round-trips by exposing a single `koan_code_execute` MCP tool that runs agent-authored JavaScript against a generated TypeScript SDK (`SDK.Entities.*`).

### Why v1 Was Retired
- Dragged `Jint` and `Acornima` into every `Koan.Mcp` consumer even when only standard MCP tools were desired.
- `koan_code_validate` executed `new Engine().Execute($"({code})")` **without** `LimitMemory`, `TimeoutInterval`, `MaxStatements`, or `CancellationToken`—an immediate CPU/memory DoS vector.
- Maintained a parallel `NewtonsoftJsonFacade` and synchronous-only JS proxy (`Jint` lacked async/await parity over `EndpointToolExecutor`), creating subtle behavioral drift from real MCP tools.

### Greenfield Re-Entry Design
- Keep `Koan.Mcp` lean, zero-JS-engine, and 100% `System.Text.Json`.
- If multi-step agent batching returns, deliver it either as:
  1. A declarative JSON batch/pipeline tool over governed MCP verbs (zero arbitrary code execution), or
  2. A separate opt-in package (`Sylin.Koan.Mcp.Sandbox`) backed by an isolated WebAssembly (`Wasmtime` / WASI) fuel-metered guest with async host imports.

---

## 8. Local CLI & Aspire Orchestration (`shelved/orchestration-*`)

### Original Intent
Provide `koan up` / `koan doctor` Docker Compose topology provisioning and `.NET Aspire` AppHost resource extensions (`shelved/orchestration-cli`, `shelved/orchestration-aspire`).

### Why v1 Was Retired
- Kept as non-building `shelved/` source trees referencing pre-1.0 APIs and bespoke `ConnectionStringParser` heuristics while `ServiceDiscoveryCoordinator` evolved separately.

### Greenfield Re-Entry Design
- Integrate `.NET Aspire` via a thin, standard `Aspire.Hosting` integration package that feeds connection strings into `IConfiguration` (`ConnectionStrings:{source}`), where Koan's `ServiceDiscoveryCoordinator` already resolves them without custom parsers.

---

## 9. Adapter size beyond twice the estimate (adapter convergence `Z2`)

### Original Intent
The adapter convergence ([ARCH-0151](../decisions/ARCH-0151-adapter-layers-publish-tools-and-specs.md)) set each
adapter an estimate of the lines it keeps once the layers hold the shared work. The measure of 2026-12-09
(`docs/archive/adapter-convergence/LEDGER.md`, entry `Z2`) found 33 of 51 adapters above twice their estimate.

### Why This Is Deferred
Most of those adapters are explained by the four parts the estimates name: store spelling, the store class, the
factory and options. Eight keep a part outside them. The owner accepted the gap with revised estimates and ruled that
an adapter with such a part is recorded here, not given a card (decision `O5`).

| Adapter | Lines now | Part outside the named four | What would reduce it |
|---|---|---|---|
| Firebird | 2,009 | parameter binder 398 | the binder's type mapping moves into the relational layer if a second dialect needs it |
| Mongo | 3,928 | codec 483, schema 428, values 227, inspector 200, neutral reader 118, source integration 108 (1,564) | a shared document-side owner for the inspector, neutral reader, schema and source-integration roles |
| Couchbase | 2,520 | clusters 226, schema 180, inspector 123, neutral reader 119, source integration 104 (752) | the same shared owner as Mongo; both repeat the four roles |
| CouchDB | 2,171 | HTTP client 482, endpoint 101 (583) | the client beside a shared HTTP document-store client, if a second HTTP document store appears |
| Redis (record) | 1,199 | entity plan 150, source integration 123 (273) | the key-value layer's plan, if a second key-value store needs the same plan |
| DynamoDB | 1,915 | tables 204, clients 173, batching 136 (513); options 262 | the AWS shared source (`src/Connectors/Shared/Aws`) takes clients, if S3 shares them |
| Storage Local | 747 | retention sweep 195 | none planned: the sweep is a feature the estimate did not count |
| Auth Microsoft | 210 | issuer rule 182 | none planned: Microsoft's issuer validation is its own rule |

The DuckDB analytics sink (698 lines) is a separate capability that the baseline already counts apart from the
adapter.

### Greenfield Re-Entry Design
- A reduction is a card only when a second adapter needs the same code, so that the shared owner is designed from two
  users and not from one. Until then the revised estimates in the ledger entry stand.
- The next measure (`C2`, or the next initiative's baseline) compares each adapter with its revised estimate.

---

## 10. Adapter convergence register rows and card `F4` (adapter convergence `C2`)

### Original Intent
The adapter convergence ([ARCH-0151](../decisions/ARCH-0151-adapter-layers-publish-tools-and-specs.md),
[ARCH-0152](../decisions/ARCH-0152-data-kernel-one-binding-and-pillar-facets.md)) kept a consolidation register. At `C2`
(`docs/archive/adapter-convergence/LEDGER.md`, entry "C2 register closure") every row was closed with code or
evidence, or moved here. These are the moved rows. Each waits for a pull, not a schedule: a defect, an application
need, or the next data-spine plan.

### Why This Is Deferred
Each row needs a design decision, a card larger than a register fix, or evidence only a Docker run or a measure
gives. Owner decision `O18` (2026-12-09) put card `F4` here.

| Rows | What stays open | Why it waits | What would close it |
|---|---|---|---|
| `F4` (`R97`, `R98`, `R99`) | Thirteen non-relational factories repeat the misconfigured descriptor, the `auto` test, the provisioning-consent read (ten places) and the `NodeNotReadyException` entry of their failure map (twenty copies that disagree: `MissingDependency` is `NotFound` in five stores and `Unreachable`, which retries, in eleven). A store that parses its own connection string still receives `zen-garden://` | Decision `O18`: backlog. It changes the classification of five failure maps and needs `forge-verify` on nine adapters | Card `F4` from the `F3` proposal: `ServiceIntent.IsUnresolved` and the binding's `Route(configured)` (`R97`), Core classifies `NodeNotReadyException` once (`R98`, with a ruling on whether `MissingDependency` retries), `DataSourcePlan.ProvisionConsent` is the one read (`R99`); `forge-verify` on the nine adapters |
| `R90`, `R91` | Lifecycle hooks carry no `DataOperationContext`; entries read the ambient a second time in one call | A hook context that carries the operation is design work | The next data-spine plan |
| `R92` | `TablesAtBoot`, `TtlPurgeService` and `LexicalIndexHealthContributor` ready every Entity the process discovered, not the Entities the host composed | No host-scoped Entity set exists; `EntityCatalog`, `DataApplicationManifest` and `KoanRegistry` are process-wide in membership | A host-scoped Entity set compiled at composition, read by the three consumers |
| `R93` | A fresh relational host judges a window from the mapping before the first bind; execution re-checks the bound traits and refuses the first window on a column that does not keep order (`SqliteStoredEncodingsSpec`) | `ReadExecutor` does not bind the store before it compiles the plan (checked at `C2`); binding is I/O and needs a store-side prepare step that no contract names | A prepare step on the store contract that the executor awaits before `ReadPlan.Compile`; then `SqliteStoredEncodingsSpec` expects a served result |
| `R94` | `ReadScopeFilter` still merges the isolation and non-isolation scopes into one filter (checked at `C2`); `ReadScopeFold.Classes` is specified but no read consumes the pinned, movable and Koan-only classes | The read plan and every `ReadScopeFilter` caller (about twenty) change together | A card in the next data-spine plan: the plan carries the classified scope, and `ReadScopeFilter` goes |
| `R95` | Lexical `Search` refuses a caller scope that leaves a residual after `FilterSplitter.Split` | A residual needs candidate loading and widening, a new read path | The vector residual treatment once lexical matches can be loaded and judged |
| `R96` | Couchbase declares no null placement, so a seek across a nullable member is judged by Koan | Needs a live Couchbase | Spell the order term `IFMISSING(expr, NULL)`, declare `NullPlacement.Low`, and a container test with a document that lacks the member beside one that holds null, streamed and keyset-paged |
| `R100` | Six `RW5` changes have no spec that fails without them | The proof is a run, and the `C2` clustered rerun reads existing assertions | After the rerun: a spec per change that fails on the old code, where the rerun shows none does |
| `R101` | A descending string seek on a nulls-low store adds an `OR IS NULL` disjunct that may weaken index range use | Needs a large table and a plan read; no change before a measure | A measured plan on a large relational table |
| `R102` | Six fixtures still probe a container and then bind it (`Auth.Integration`, `Auth.Server`, Chroma, ElasticSearch, `AiSeveralServersSpec`, `RootTrustSpec`) | Each change is proved only with its container | Bind first and let the host's node probe it, or take the endpoint from the fixture's readiness; proved in a Docker run |
| `R103`, `R70` | The 29 Docker suites keep `DisableTestParallelization` for a reason `T4` and `T6` removed | Removing it is proved only by a Docker rerun | Remove the attribute per suite and rerun; a suite stays serial only for a named external, singular resource |
| `R66` | `LocalFileClassificationKeyProvider.Save` commits with `File.Move(overwrite)`, which Windows refuses while a reader holds the target | `LocalRoute.Replace` is asynchronous and `Save` runs synchronously under a lock; the fix is a synchronous Core overload (a Core change) | A synchronous `LocalRoute` replace in Core, used by the provider |
| `R49` | `FieldPolicy.Resolve(MemberInfo)` is read for Entity members in 24 places outside the data layer beside `EntityMember.Policy` | A sweep across Web, MCP and AI readers | Each reader reads `EntityMember.Policy` through `EntityDescriptor.MemberOf` |
| `R53` | Storage restates the case rule as `StorageNameCasing` beside Core `NameCasing` | A Storage contract change | `StorageNameCasing` becomes Core `NameCasing` under the profile's `NameGrammar` |
| `R56` | `EntityDescriptor.Family` holds admitted variants as process-wide state | No action unless two hosts in one process need different variant sets | A spec that needs two hosts with different variant sets, then the move to `EntityCatalog` |
| `R106` | A Koan-judged stream over a store with no query engine (InMemory, Json, Redis, DynamoDb) or a filter the store cannot spell (CouchDB `$like`) re-reads its candidates for each batch, so a stream costs one full scan per batch | The cross-adapter `IdentitySeekConvergence` guarantee needs a whole read per call (READ-WINDOW section 3); a snapshot would hand out rows deleted, or miss rows inserted, after the first batch (consultant ruling, `C2`) | A store that declares a window (an ordered, seekable read of its own) serves the stream; no snapshot |
| `R18` | Local storage keeps its own `.koan/storage` default (`LocalStorageConstants.DefaultBasePath`) and the classification key provider its own path; every other family states its default through `LocalRoute.Of` | Storage and classification have no node whose route the default could hang on | Each declares its default through `LocalRoute.Of` when its node is next rebuilt |
| `R28` | Background loops with their own delay and stop handling remain (`HealthProbeScheduler`, the outbox sweeper, the analytics projection refresh, the embedding worker); the last two read the wall clock | Each belongs to a family rebuild that did not happen in this epic | Each loop runs on `AdapterWorker` and `RetrySchedule`, wall-clock loops first |
| `R30` | The web adapter-surface kit still states capabilities by fixture flags (`IAdapterCapabilities`, `SupportsJsonPatch` and its siblings) beside the node's binding | The web kit was not rebuilt on `AdapterConformance` | The web kit reads `AdapterNode.Capabilities` and skips nothing for a missing capability |
| `R31` | The AI and RabbitMQ discovery adapters still derive `ServiceDiscoveryAdapterBase`, whose probe binds its client to `TimeProvider.System` | Their nodes do not yet fold discovery into the node's probe | Each folds discovery into its node's probe on the host clock |
| `R33` | Whether a provider is elected is still answered per pillar for Cache and the AI modules; Data, Vector and Redis read `ProviderElections` | Those pillars were not rebuilt on the node's elected requirement | Each reads `ProviderElections` once, as Data and Vector do |
| `R67` | Mongo has no issuer for its index and field names; the relational side closed in `RL4` | The Mongo document path was not moved onto `StorageNameGenerator` | Mongo issues its index names through the same generator |

### Greenfield Re-Entry Design
- `F4` is built after a ruling on whether a `MissingDependency` node retries, because that ruling decides the
  one Core classification that replaces the twenty copies.
- The data-spine rows (`R90` to `R95`) belong to one plan: the operation and the classified scope travel in the
  read plan and the hook context, and the ambient reads that remain go.
