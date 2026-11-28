---
title: "Day 2 Strategic Roadmap — Post-Greenfield & AI-Native Horizons"
type: PLAN
status: active
date: 2026-11-27
owner: leonaquitaine
theme: strategic product horizons
domain: architecture
audience: [developers, architects, maintainers]
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: reviewed
  scope: strategic roadmap over Koan 2.0 (Waves 1-14) foundation and AI-native primitives
---

# Day 2 Strategic Roadmap — Post-Greenfield & AI-Native Horizons

> [!NOTE]
> **Purpose:** Captures the Koan 2.0 foundation completed across Waves 1–14 (`EntityShapeRegistry`,
> `IConfiguredEntity`, `EntityScope<T>` `Where(...)`, `[Searchable]` 3-tier search, `Lifecycle.States(...)`,
> `[Command]` endpoints with `Idempotency-Key`, `EntityContext.Atomic(...)`, `Entity.Mutate(...)`,
> `[Privileged]`/`[Secret]` + `EntityAccess<T>` cross-surface parity, `BlobRef`/`MediaRef` post-commit
> GC, `ScopePlan`, `RelationalTransactionHub`, `IAiWork<TIn, TOut>`, `AiShape<T>`, `KOAN001`–`KOAN015`,
> `Problem`, `WorkloadIdentity`, `KoanTestHost`, `KoanWebTestHost`, and `InMemoryAiAdapter`) and the
> six Day-2 strategic horizons unlocked by it. Persisted in-repo so future sessions inherit the
> roadmap cleanly.

```mermaid
flowchart TD
    Base["Waves 1–14 Koan 2.0 Foundation<br/>EntityShapeRegistry · EntityScope &amp; Searchable · Lifecycle.States · EntityContext.Atomic &amp; [Command] · Privileged &amp; EntityAccess Parity · OpenAPI 3.1 · IAiWork · KOAN001–015 · KoanWebTestHost"]
    Base --> W8["Wave 8–14 Symmetry &amp; Hardening<br/>Domain-Verb &amp; State-Machine MCP · KOAN001–015 &amp; NativeAOT · Uncertain Cascade · Playbook/Job Steps · BlobRef/MediaRef GC · [Ttl] &amp; [Parent OnDelete] · AssertAi"]
    W8 --> H1["Horizon 1: Speculative Agent Sandboxes<br/>Multi-step savepoint rehearsal + multi-entity diff + HITL commit"]
    W8 --> H2["Horizon 2: Compliance-by-Construction<br/>Compile/CI Data &amp; AI Governance BOM (HIPAA / GDPR / SOC2)"]
    W8 --> H3["Horizon 3: Sovereign Continuum<br/>Single-binary NativeAOT offline edge/desktop → Multi-tenant cloud"]
    W8 --> H4["Horizon 4: Sylin.Koan.Studio &amp; MCP Apps<br/>Zero-UI-code operational backoffice + Parked/Uncertain HITL inbox"]
    W8 --> H5["Horizon 5: Governed Agentic Mesh<br/>In-process modular monolith → ScopePlan &amp; WorkloadIdentity peer federation"]
    W8 --> H6["Horizon 6: Open Agentic Framework Eval Benchmark<br/>Tokens, LOC, latency &amp; zero-leak proof vs. raw .NET &amp; TS stacks"]
```

---

## Wave 8 Bridge — Dual Cloud/CLI Transports, Unified Attachments & Agentic Symmetry

1. **Dual Cloud + Local Subscription CLI Endpoints, Startup Discovery & Live Selection:**
   - `Sylin.Koan.AI.Connector.OpenAI` (`openai` + `codex`), `Sylin.Koan.AI.Connector.Anthropic`
     (`anthropic` + `claude`), and `Sylin.Koan.AI.Connector.Gemini` (`gemini` + `gemini` CLI) each
     contribute both a Cloud HTTP endpoint (`Priority = 50`) and a sandboxed local CLI endpoint
     (`Priority = 30`) over one shared `IAiAdapter` and multi-file `AiAttachment` contract (`byte[]`,
     `MediaEntity`, `IStorageObject`, images, PDFs, text).
   - Startup discovery probes every referenced Cloud, CLI, and local endpoint without spending
     tokens (`Functional`, `Unauthenticated`, `Unavailable` + `SetupHint`), elects a deterministic
     default when multiple providers are simultaneously functional, and exposes live runtime
     inspection and switching via `Ai.Sources` / `IAiSourceControl`, the unified `Koan:Providers`
     switchboard (`Ai`, `Ai.Imagine`, `Ai.Embed`, `Data`, `Vector`, `Storage`, `Cache` with
     `Most Specific Verb -> Default "Ai" Fallback (if supported) -> Automatic Capability Election`
     semantics), and `Koan.AI.Web` (`GET /ai/sources`, `POST /ai/sources/select`).
2. **Domain Verbs as Governed Tools (`[Mcp]` on `Entity` Instance Methods):**
   - Public instance methods on an `[Mcp]` `Entity` decorated with `[Mcp("...")]` and optional
     `[Access(...)]` project `{entity}_{method_snake_case}` tools into both MCP `tools/list` and
     `[Tools<TEntity>]` for `AiAgent`.
   - Runtime execution loads the entity inside ambient `Tenant` `Scope`, enforces `[Access]` and
     `[Version]` optimistic concurrency, executes the domain verb, converts `Refusal` to `Problem`,
     and redacts `[Classified]` properties on returned state.
3. **Compile-Time AI Guardrails (`KOAN008`–`KOAN009`) & NativeAOT `AiWorkShape`:**
   - `KOAN008` rejects `[Tools<T>]` when `IEntity` `T` lacks `[Mcp]` / `[McpEntity]`.
   - `KOAN009` rejects `[Prompt("...")]` and `[Embed("...")]` templates referencing non-existent
     `{Property}` or `{Dotted.Path}` placeholders on the target type.
   - `RegistrySourceGenerator` compiles `[Prompt]`, `[Tools<...>]`, and `[AiEvaluator]` metadata so
     `AiAgent` and `AiJudge` run reflection-free under NativeAOT.
4. **System-1 → System-2 `Uncertain` Cascade (`Ai.Judge`):**
   - Local `IEvaluatorAdapter` (`Onnx` JEV, ~2 ms, zero token cost) resolves `Passed` and `Rejected`
     verdicts locally and escalates only `Uncertain` grey-band evaluations to a configured System-2
     structured-schema provider (`OpenAI`, `Anthropic`, `Gemini`, `Ollama`), recording both steps in
     `AiTraceScope`.
5. **Full `IAiWork<TIn, TOut>` Symmetry:**
   - `[Mcp("...")]` on `AiPlaybook<TIn, TOut>` and `AiAgent` (loading `TIn` by `{ id }` inside
     ambient `Scope` when `TIn : IEntity`), plus hierarchical `[Tools<TEntity, TPlaybook, TAgent>]`
     with nested `AiStepReceipt` traces.
   - Live `Ai.StreamTrace(...)` `IAsyncEnumerable<AiTraceEvent>` and `Koan.AI.Web` SSE streaming for
     plain-C# playbooks without changing playbook authoring.
   - Durable `Playbook.Enqueue(entity, ct)` over `Koan.Jobs` forwarding live trace steps into
     `JobProgress`.
   - Graph-aware `entity.WithRelatives(ct).Understand<T>(ct)` (scrubbing `[Classified]` across all
     related entities), `Entity`-backed `AiSession` multi-turn agent memory, `[Cacheable(seconds)]`
     memoization on deterministic `IAiWork`, and `AssertAi` behavioral/budget test assertions.

---

## Horizon 1 — Speculative Agent Sandboxes (Multi-Step Rehearsal)

- **Problem Solved:** Single-tool `dryRun` cannot rehearse multi-step workflows where Step 3 reads
  what Step 1 mutated. Enterprises block autonomous agent deployment when multi-step plans carry
  unpreviewed blast-radius risk.
- **Koan Primitives Leveraged:**
  - `RelationalTransactionHub` (`HeldTransaction` + savepoints across the relational engines),
  - Commit-deferred `Communication` outbox, `[Cacheable]` invalidation, and `[Embed]` deferral,
  - Domain-verb `[Mcp]` methods, `EntityShapeRegistry` mutation tracking, and `MutationDeltaProjector`,
  - Standardized `Problem` refusals when a rehearsed step violates `[Required]`, `[Access]`, or
    `Lifecycle.States`.
- **Day 2 Deliverable:**
  - Introduce a bounded-TTL `mcp/session/rehearse` transactional lease: an agent executes $N$
    sequential domain-verb tool calls, playbooks, and queries inside an isolated savepoint, reading
    its own uncommitted state while zero external side effects fire.
  - Emit a signed **Rehearsal Receipt** containing the multi-entity before/after diff, `AiReceipt`
    step trace, validation verdicts, and policy evaluations. Operators or `OpsGate` workflows can
    either discard the lease or promote it to commit as one unit.
- **Boundary:** Cross-store non-relational mutations outside `RelationalTransactionHub` must be
  flagged explicitly in the receipt rather than pretending atomicity where a provider does not
  support savepoints.

---

## Horizon 2 — Compliance-by-Construction & Governance BOM

- **Problem Solved:** Security and compliance teams lack compile-time and CI-time proof that
  application developers or coding agents have not leaked PII/PHI into LLM prompts, vector metadata,
  plaintext indexes, or unguarded MCP tools.
- **Koan Primitives Leveraged:**
  - `[Privileged]`, `[Pii]`, `[Phi]`, `[Pci]`, `[Secret]` classification attributes + `AesGcmFieldCipher`
    AAD and tenant-scoped key custody + `EntityAccess<T>` cross-surface parity,
  - `KOAN001`–`KOAN015` Roslyn analyzers (including `KOAN006` / `KOAN012` prompt/embedding sensitivity
    guards and automatic `[Privileged]` / `[Classified]` scrubbing on `Understand<T>`, `Canon`, SSE,
    Vector, and MCP),
  - `IIdentityErasureContributor`, `AuditChain`, `OpsGate`, `ScopePlan`, and `koan.lock.json`.
- **Day 2 Deliverable:**
  - Extend `Koan.Packaging` / `koan.lock.json` to emit a machine-verifiable **Governance Manifest**
    (`koan.governance.json`) at build time.
  - Inventory every classified Entity field, its encryption/AAD posture, AI prompt and vector
    exclusion proof, GDPR erasure contributor coverage, and `[Access]` / `OpsGate` exposure surface
    for instant SOC2, HIPAA, and GDPR audit evidence.
- **Boundary:** A build-time governance manifest proves code-level posture and exclusions; runtime
  key custody, backup retention, and infrastructure access remain operator responsibilities.

---

## Horizon 3 — Sovereign Continuum (Edge-to-Cloud Without Rewrite)

- **Problem Solved:** Teams currently build one stack for local, desktop, or air-gapped edge tools
  (often Rust/Go + SQLite) and rewrite from scratch when graduating to multi-tenant cloud SaaS.
- **Koan Primitives Leveraged:**
  - `NativeAOT` + `EntityShapeRegistry` + `AiWorkShape` + `SQLite` + `SqliteVec` + `DuckDB` +
    `.koan/storage` + `DataJobLedger` + local `ONNX` (Embed + JEV) / `Ollama` / `LlamaCpp` /
    `ComfyUI`,
  - `ScopePlan` (`Logical | Container | Physical` isolation modes), `IConfiguredEntity`,
    `WorkloadIdentity`, `Sylin.Koan.Data.Cutover`, and cloud frontier AI connectors (`OpenAI`,
    `Anthropic`, `Gemini`).
- **Day 2 Deliverable:**
  - First-class **Single-Binary Sidecar & Edge Packaging Profile**
    (`dotnet publish -p:KoanProfile=SovereignEdge`) bundling `stdio` + loopback HTTP MCP with
    embedded SQLite, SqliteVec, DuckDB, ONNX, and local storage.
  - Zero-code promotion of the identical domain `.csproj` to multi-tenant cloud (`Postgres` +
    `Qdrant` + `Redis` + OIDC + frontier AI) driven solely by connector references, `ScopePlan`, and
    configuration.
- **Boundary:** Provider parity differences remain explicit in capability declarations and must
  still be proven against the target engine.

---

## Horizon 4 — `Sylin.Koan.Studio` & Interactive MCP Apps (+ HITL Inbox)

- **Problem Solved:** Every business application still hand-builds admin CRUD tables, domain-verb
  action buttons, analytics dashboards, and human-in-the-loop (HITL) review queues for uncertain AI
  extractions or Canon merges.
- **Koan Primitives Leveraged:**
  - `EntityShapeRegistry`, `AiShape<T>`, domain-verb `[Mcp]` metadata, `?access=true`
    (`AccessProjection`), `Lifecycle.States`,
  - `Canon` `Parked` records and `AiJudge` `Uncertain` dispositions,
  - `Analytics` shape/facets/deltas, `[StreamChanges]` & `Ai.StreamTrace` SSE, and
    `McpSurfaceProjector`.
- **Day 2 Deliverable:**
  - Opt-in `Sylin.Koan.Studio` package rendering both a browser operational console (packaging
    `PulseDesk`'s Dev Ribbon pattern) and interactive **MCP App UI views** directly from compiled
    Entity, AI, Analytics, and Canon metadata.
  - Built-in **HITL Inbox** to inspect, repair, approve, or reject `Parked` Canon reconciliations,
    `Uncertain` `AiPlaybook` escalations, and Horizon 1 rehearsed agent mutations, with live
    progress streamed over SSE.
- **Boundary:** Studio projects operational surfaces over governed Entity/AI/Canon/Analytics
  contracts; it enforces the exact `[Access]` and `ScopePlan` policies of the host and never
  bypasses domain validation.

---

## Horizon 5 — Modular Monolith to Governed Agentic Mesh

- **Problem Solved:** Premature microservices drown small teams in distributed failure modes, while
  unstructured monolith coupling makes process extraction painful once a domain outgrows one host.
- **Koan Primitives Leveraged:**
  - `[ProvidesCapability]` / `[RequiresCapability]` module constitution,
  - `ScopePlan` and `KoanContextCarrierRegistry`,
  - `WorkloadIdentity` (ES256 workload tokens), W3C `Activity` + `AiReceipt` trace propagation, and
    Streamable HTTP MCP over `Entity` and `AiPlaybook` tools.
- **Day 2 Deliverable:**
  - Typed remote peer mounting (`AddKoanPeer("billing", ...)`): compose domain assemblies and
    specialist `AiPlaybook` / `AiAgent` tools in-process on Day 1, then extract any bounded module
    into its own host later with automatic propagation of cryptographic `WorkloadIdentity`, tenant
    `ScopePlan` bindings, and distributed traces across HTTP and MCP boundaries.
- **Boundary:** Extracting a module across a network boundary introduces partial-failure and latency
  semantics; `RelationalTransactionHub` local transactions do not span remote peers.

---

## Horizon 6 — Open Agentic Framework Eval Benchmark

- **Problem Solved:** In the agentic coding era, coding agents and engineering leads select stacks
  based on token efficiency, compile-time feedback (`KOAN001`–`KOAN015`), and first-pass test pass
  rates—yet no open benchmark measures full-stack agentic correctness end to end.
- **Koan Primitives Leveraged:**
  - Concise `Entity` + `IConfiguredEntity` + `AiPlaybook` vertical slices, `.NET 10` single-file
    `app.cs` quickstart,
  - `KOAN001`–`KOAN015` compile-time diagnostics, self-explaining `Problem` /
    `/.well-known/Koan/facts` receipts,
  - 1 ms `KoanTestHost` + `KoanWebTestHost` + `InMemoryAiAdapter` + `AssertAi` integration testing.
- **Day 2 Deliverable:**
  - Publish a reproducible open benchmark suite prompting frontier and fast coding models to build
    an identical multi-tenant, field-encrypted, semantically searchable, AI-playbook-backed
    application across Raw ASP.NET Core, Next.js + Prisma, and Koan.
  - Measure lines of code, tokens consumed, wall-clock iterations to green, and pass rate against an
    automated security, tenant-isolation, concurrency, and grounding conformance suite.
- **Boundary:** Benchmark tasks and prompts must be versioned and executed reproducibly against
  published packages so results stay auditable and free of cherry-picked scaffolding.
