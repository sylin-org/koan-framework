---
title: "Day 2 Strategic Roadmap — Post-Greenfield Horizons"
type: PLAN
status: active
date: 2026-11-26
owner: leonaquitaine
theme: strategic product horizons
domain: architecture
audience: [developers, architects, maintainers]
last_updated: 2026-11-26
framework_version: v1.0.0
validation:
  date_last_tested: 2026-11-26
  status: reviewed
  scope: strategic roadmap over greenfield v2 primitives
---

# Day 2 Strategic Roadmap — Post-Greenfield Horizons

> [!NOTE]
> **Purpose:** Captures the six strategic product and platform initiatives unlocked directly by the
> Waves 1–5 greenfield foundation (`EntityShape<T>`, `IConfiguredEntity`, `ScopePlan`,
> `RelationalTransactionHub`, commit-deferred side effects, `KOAN001`–`KOAN004`, `Problem`,
> `WorkloadIdentity`, and `KoanTestHost`). Persisted in-repo so future sessions inherit the roadmap
> cleanly.

```mermaid
flowchart TD
    Base["Waves 1–5 Greenfield Foundation<br/>EntityShape&lt;T&gt; · IConfiguredEntity · ScopePlan · RelationalTransactionHub · Commit Outbox · KOAN001–004 · Problem · WorkloadIdentity · KoanTestHost"]
    Base --> H1["Horizon 1: Speculative Agent Sandboxes<br/>Multi-step savepoint rehearsal + multi-entity diff + HITL commit"]
    Base --> H2["Horizon 2: Compliance-by-Construction<br/>Compile/CI Data &amp; AI Governance BOM (HIPAA / GDPR / SOC2)"]
    Base --> H3["Horizon 3: Sovereign Continuum<br/>Single-binary NativeAOT offline edge/desktop → Multi-tenant cloud"]
    Base --> H4["Horizon 4: Sylin.Koan.Studio &amp; MCP Apps<br/>Zero-UI-code operational backoffice + Parked/Approval HITL inbox"]
    Base --> H5["Horizon 5: Governed Agentic Mesh<br/>In-process modular monolith → ScopePlan &amp; WorkloadIdentity peer federation"]
    Base --> H6["Horizon 6: Open Agentic Framework Eval Benchmark<br/>Tokens, LOC, latency &amp; zero-leak proof vs. raw .NET &amp; TS stacks"]
```

---

## Horizon 1 — Speculative Agent Sandboxes (Multi-Step Rehearsal)

- **Problem Solved:** Single-tool `dryRun` cannot rehearse multi-step workflows where Step 3 reads
  what Step 1 mutated (for example: create an order, reserve inventory, recompute totals, and
  verify downstream invariants). Enterprises block autonomous agent deployment when multi-step plans
  carry unpreviewed blast-radius risk.
- **Koan Primitives Leveraged:**
  - `RelationalTransactionHub` (`HeldTransaction` + savepoints across the relational engines),
  - Commit-deferred `Communication` outbox and `[Cacheable]` invalidation,
  - `EntityShape<T>` mutation tracking and `MutationDeltaProjector`,
  - Standardized `Problem` refusals when a rehearsed step violates `[Required]`, `[Access]`, or
    `Lifecycle.Transitions`.
- **Day 2 Deliverable:**
  - Introduce a bounded-TTL `mcp/session/rehearse` transactional lease: an agent executes $N$
    sequential tool calls and queries inside an isolated savepoint, reading its own uncommitted state
    while zero external side effects (emails, webhooks, queue messages, cache evictions) fire.
  - Emit a signed **Rehearsal Receipt** containing the multi-entity before/after diff, validation
    verdicts, and policy evaluations. Operators or `OpsGate` workflows can either discard the lease
    or promote it to commit as one unit.
- **Boundary:** Cross-store non-relational mutations outside `RelationalTransactionHub` must be
  flagged explicitly in the receipt rather than pretending atomicity where a provider does not
  support savepoints.

---

## Horizon 2 — Compliance-by-Construction & Governance BOM

- **Problem Solved:** Security and compliance teams lack compile-time and CI-time proof that
  application developers or coding agents have not leaked PII/PHI into LLM prompts, vector metadata,
  plaintext indexes, or unguarded MCP tools.
- **Koan Primitives Leveraged:**
  - `[Pii]`, `[Phi]`, `[Pci]`, `[Secret]` classification attributes + `AesGcmFieldCipher` AAD and
    tenant-scoped key custody,
  - `KOAN001`–`KOAN004` Roslyn analyzers (catching unguarded classified fields, missing tenant/access
    invariants, and anti-patterns at compile time),
  - `IIdentityErasureContributor`, `AuditChain`, `OpsGate`, `ScopePlan`, and `koan.lock.json`.
- **Day 2 Deliverable:**
  - Extend `Koan.Packaging` / `koan.lock.json` to emit a machine-verifiable **Governance Manifest**
    (`koan.governance.json`) at build time.
  - Inventory every classified Entity field, its encryption/AAD posture, vector/embedding exclusion
    proof, GDPR erasure contributor coverage, and `[Access]` / `OpsGate` exposure surface for
    instant SOC2, HIPAA, and GDPR audit evidence.
- **Boundary:** A build-time governance manifest proves code-level posture and exclusions; runtime
  key custody, backup retention, and infrastructure access remain operator responsibilities.

---

## Horizon 3 — Sovereign Continuum (Edge-to-Cloud Without Rewrite)

- **Problem Solved:** Teams currently build one stack for local, desktop, or air-gapped edge tools
  (often Rust/Go + SQLite) and rewrite from scratch when graduating to multi-tenant cloud SaaS.
- **Koan Primitives Leveraged:**
  - `NativeAOT` + `SQLite` + `SqliteVec` + `DuckDB` + `.koan/storage` + `DataJobLedger` + local
    `ONNX`/`Ollama`/`LlamaCpp`,
  - `ScopePlan` (`Logical | Container | Physical` isolation modes) and `IConfiguredEntity`,
  - `WorkloadIdentity` and `Sylin.Koan.Data.Cutover`.
- **Day 2 Deliverable:**
  - First-class **Single-Binary Sidecar & Edge Packaging Profile**
    (`dotnet publish -p:KoanProfile=SovereignEdge`) bundling `stdio` + loopback HTTP MCP with
    embedded SQLite, SqliteVec, DuckDB, and local storage.
  - Zero-code promotion of the identical domain `.csproj` to multi-tenant cloud (`Postgres` +
    `PgVector` + `Redis` + OIDC) driven solely by connector references, `ScopePlan`, and
    configuration.
- **Boundary:** Provider parity differences (such as SQLite single-writer locks vs. Postgres
  concurrent MVCC, or local storage vs. networked storage) remain explicit in capability declarations
  and must still be proven against the target engine.

---

## Horizon 4 — `Sylin.Koan.Studio` & Interactive MCP Apps (+ HITL Inbox)

- **Problem Solved:** Every business application still hand-builds admin CRUD tables, state
  transition buttons, analytics dashboards, and human-in-the-loop (HITL) review queues for
  uncertain AI extractions or Canon merges.
- **Koan Primitives Leveraged:**
  - `EntityShape<T>`, `?access=true` (`AccessProjection`), `Lifecycle.Transitions`,
  - `Canon` `Parked` records and recovery surfaces,
  - `Analytics` shape/facets/deltas, `[StreamChanges]` SSE, and `McpSurfaceProjector`.
- **Day 2 Deliverable:**
  - Opt-in `Sylin.Koan.Studio` package rendering both a browser operational console and interactive
    **MCP App UI views** directly from compiled Entity, Analytics, and Canon metadata.
  - Built-in **HITL Inbox** to inspect, repair, approve, or reject `Parked` Canon reconciliations and
    Horizon 1 rehearsed agent mutations, with live progress streamed over `[StreamChanges]` SSE.
- **Boundary:** Studio projects operational surfaces over governed Entity/Canon/Analytics contracts;
  it enforces the exact `[Access]` and `ScopePlan` policies of the host and never bypasses domain
  validation.

---

## Horizon 5 — Modular Monolith to Governed Agentic Mesh

- **Problem Solved:** Premature microservices drown small teams in distributed failure modes, while
  unstructured monolith coupling makes process extraction painful once a domain outgrows one host.
- **Koan Primitives Leveraged:**
  - `[ProvidesCapability]` / `[RequiresCapability]` module constitution,
  - `ScopePlan` and `KoanContextCarrierRegistry`,
  - `WorkloadIdentity` (ES256 workload tokens), W3C `Activity` trace propagation, and Streamable
    HTTP MCP.
- **Day 2 Deliverable:**
  - Typed remote peer mounting (`AddKoanPeer("billing", ...)`): compose domain assemblies
    in-process on Day 1, then extract any bounded module into its own host later with automatic
    propagation of cryptographic `WorkloadIdentity`, tenant `ScopePlan` bindings, and distributed
    traces across HTTP and MCP boundaries.
- **Boundary:** Extracting a module across a network boundary introduces partial-failure and latency
  semantics; `RelationalTransactionHub` local transactions do not span remote peers.

---

## Horizon 6 — Open Agentic Framework Eval Benchmark

- **Problem Solved:** In the agentic coding era, coding agents and engineering leads select stacks
  based on token efficiency, compile-time feedback (`KOAN001`–`KOAN004`), and first-pass test pass
  rates—yet no open benchmark measures full-stack agentic correctness end to end.
- **Koan Primitives Leveraged:**
  - Concise `Entity` + `IConfiguredEntity` vertical slices, `.NET 10` single-file `app.cs`
    quickstart,
  - `KOAN001`–`KOAN004` compile-time diagnostics, self-explaining `Problem` / `/.well-known/Koan/facts`
    receipts,
  - 3-line `await using var host = await KoanTestHost.StartAsync();` integration testing.
- **Day 2 Deliverable:**
  - Publish a reproducible open benchmark suite prompting frontier and fast coding models to build
    an identical multi-tenant, field-encrypted, semantically searchable, background-job-backed
    application across Raw ASP.NET Core, Next.js + Prisma, and Koan.
  - Measure lines of code, tokens consumed, wall-clock iterations to green, and pass rate against an
    automated security, tenant-isolation, and concurrency conformance suite.
- **Boundary:** Benchmark tasks and prompts must be versioned and executed reproducibly against
  published packages so results stay auditable and free of cherry-picked scaffolding.
