---
type: ARCHITECTURE
domain: engineering
title: "Deferred Capabilities & Prototype Post-Mortem"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-11-25
framework_version: v2.0.0
validation: 2026-11-25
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
- Retrieval steps coupled directly to bespoke prompt string interpolation instead of composing with `Koan.Data.AI` (`Entity.Ai`) and `Koan.AI.Prompt`.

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
- Kept as non-building `shelved/` source trees referencing pre-1.0 APIs and bespoke `ConnectionStringParser` heuristics while `ZenGarden` and `ServiceDiscoveryCoordinator` evolved separately.

### Greenfield Re-Entry Design
- Integrate `.NET Aspire` via a thin, standard `Aspire.Hosting` integration package that feeds connection strings into `IConfiguration` (`ConnectionStrings:{source}`), where Koan's `ServiceDiscoveryCoordinator` already resolves them without custom parsers.

---

## 9. ZenGarden (Autonomous Local Stone/Offering Sidecar Discovery) (`Koan.ZenGarden` & `Koan.ZenGarden.Contracts`)

### Original Intent
Give local-first Koan applications zero-config sidecar discovery of infrastructure offerings (`mongodb`, `ollama`, `weaviate`, S3 seed-banks) via `zen-garden://` connection-intent URIs, UDP/SSE Moss/Koi topology discovery, disk-persisted stone rosters, and runtime capability wishes (`ZenGarden.Offering`, `ZenGarden.Storage`, `ZenGarden.Capability`).

### Why v1 Was Retired
- `ZenGardenClient` grew into a `3,493`-LOC god-class combining UDP broadcast probing, HTTP/SSE topology streaming, disk roster caching, container-host fallback heuristics, and capability-wish state machines.
- Constructor and initialization paths performed blocking network/UDP/SSE I/O and static `AppHost.Current` service-locator lookups instead of participating cleanly as a DI-managed `IHostedService` and `IServiceDiscoveryAdapter`.
- Tightly coupled into connectors (`S3StorageProvider` injected `IZenGardenClient?` and performed two-hop synchronous HTTP discovery inside `GetClient()`), leaking `Koan.ZenGarden.Contracts` into connector dependency graphs even when ZenGarden was absent.

### Greenfield Re-Entry Design
- Re-introduce as an optional, self-contained `IServiceDiscoveryAdapter` package (`Sylin.Koan.Discovery.ZenGarden`) that integrates exclusively through `Koan.Core`'s `IServiceDiscoveryCoordinator` with zero contract assembly references in connectors.
- Decompose UDP/Koi probing, SSE topology streaming, and roster caching into small, single-responsibility DI-owned services with zero constructor I/O and bounded cancellation timeouts.
- Preserve explicit-intent fail-closed semantics (`zen-garden://` scheme rejection when no discovery adapter can satisfy the intent).
