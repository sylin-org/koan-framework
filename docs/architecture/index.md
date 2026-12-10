---
type: ARCHITECTURE
domain: framework
title: "Small code. Serious architecture."
audience: [architects, developers, technical-leads, ai-agents]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: reviewed
  scope: architect fit, human and agent ergonomics, landscape comparison, NativeAOT, brownfield adoption, and production ownership
---

# Small code. Serious architecture.

The two declarations are not demo sleight of hand. They are the architecture:

```csharp
public class Todo : Entity;

[Route("api/todos")]
public class TodosController : EntityController<Todo>;
```

`Todo` says what the application knows. `TodosController` says how the outside world reaches it. With
the web application bundle and SQLite connector, that is a persisted, queryable HTTP API.

The same `Entity` stays at the center when the application gains authorization, tenant isolation,
background work, events, caching, semantic and lexical search, declarative AI workflows (`AiJudge`,
`AiAgent`, `AiPlaybook`, `AiImage`), media, or governed MCP tools (`[Mcp]`). The business idea
remains visible while Koan brings the machinery together around it.

**The magic is not that Koan hides everything. It is that Koan asks you to say only what matters—and
can explain the rest.**

## Why Koan works (for humans and coding agents)

1. **10:1 context-window compression = reliability.** In typical `.NET` apps, one business noun fractures
   across 15–20 files of `DbContext` sets, repository interfaces, DTO mappers, tenant query filters,
   vector sync handlers, LLM SDK wrappers, and MCP tool classes. Koan collapses that glue into one
   compiled `Entity` spine so both human reviewers and coding agents reason over domain intent on one
   screen.
2. **References declare availability; `AddKoan()` compiles once.** Add a `Sylin.Koan.*` package and
   `RegistrySourceGenerator` emits its `KoanModule`, `EntityDescriptor` member tables,
   and `AiWorkRegistry` metadata at build time. `AddKoan()` compiles the host topology once into
   immutable runtime plans—no runtime assembly scanning on hot paths.
3. **One `Entity` spine, two governed doors.** HTTP (`EntityController<T>`, `[Command]`, and
   truthful OpenAPI 3.1) and MCP (`[Mcp]`) project from the same shape. `[Access]`, `EntityAccess<T>`
   row parity (across REST, MCP domain verbs, Analytics, Vector, and SSE), automatic scope-dimension isolation,
   `[Version]`, `Lifecycle.States(...)`, and `[Privileged]` / `[Classified]` (`[Pii]`, `[Secret]`)
   wire policies are declared once and enforced everywhere.
4. **Compile-time guardrails (`KOAN001`–`KOAN015`).** Roslyn analyzers enforce invariants as you
   type: `KOAN006` and `KOAN012` block `[Privileged]` / `[Classified]` properties from leaking into
   `[Prompt]` or `[Embed]` templates without `[AllowClassifiedAi]` (and unconditionally forbid `[Secret]`),
   `KOAN008` rejects `[Tools<T>]` on Entities missing `[Mcp]`, `KOAN009` catches broken `{Property}`
   placeholders, `KOAN013` rejects conflicting sensitivity/exclusion attributes, `KOAN014` enforces
   temporal types on `[Ttl]`, and `KOAN015` guards nullable keys on `DeleteBehavior.SetNull`.
5. **Conventions have exits.** Drop down to ordinary ASP.NET Core controllers, services, provider SDKs,
   `EntityContext.Atomic(...)`, or `Koan:Providers` configuration overrides wherever a default is not
   the right shape.

## The sovereign-to-cloud continuum and NativeAOT

Koan separates **business intent** from **runtime placement** via the unified `Koan:Providers`
switchboard (`Data`, `Vector`, `Storage`, `Cache`, `Ai`, `Ai.Imagine`):

- **Zero-key local & edge:** Start with embedded `SQLite`, `SqliteVec`, `DuckDB`, local file storage,
  in-process `ONNX` (embeddings + ~2 ms System-1 `Verify` / `AiJudge` cascade), and auto-discovered
  signed-in subscription CLIs (`claude`, `codex`, `agy` / `gemini`) or `Ollama` / `ComfyUI`.
- **Cloud scale without domain rewrite:** Flip configuration and connector references to move to
  `Postgres` / `Mongo` / `SqlServer`, `Qdrant` / `Milvus`, `RabbitMQ`, and Cloud HTTP LLMs (`Anthropic`,
  `OpenAI`, `Gemini`)—while System-1 `ONNX` continues handling clear `Passed`/`Rejected` verdicts locally
  and escalating only `Uncertain` cases to System-2 frontier models.
- **NativeAOT supported and verified:** Because `EntityDescriptor` member tables,
  `AiWorkRegistry`, `KoanModule` activation, and `KOAN001`–`KOAN015` compile structural metadata
  ahead of time, NativeAOT publishes and runs cleanly without runtime JIT code generation, while
  `KoanWebTestHost` exercises the full HTTP and data stack in milliseconds. See the
  [NativeAOT deployment boundary](../reference/operations/native-aot.md) for the nightly-verified
  connector and platform matrix.

## Where Koan shines

Koan is a strong fit when:

- business state maps naturally to Entities;
- conventions are more valuable than repeating data, API, job, AI, and MCP plumbing;
- the application should start locally (even offline or NativeAOT) and move to external cloud providers
  via `Koan:Providers` without changing its domain vocabulary;
- people and AI agents should work through the same governed application model (`[Access]`, the automatic scope dimension, `[Mcp]`); and
- architects need framework choices, costs, and AI traces (`AiReceipt`, `/.well-known/Koan/facts`) to remain visible at runtime.

Take a different path, or keep Koan at a smaller boundary, when the design depends on:

- a support lifecycle beyond Koan's current 2.x compatibility contract;
- general distributed transactions across heterogeneous non-relational providers;
- silent failover between providers with different consistency or query guarantees; or
- framework-owned infrastructure provisioning, backup, or disaster recovery.

Koan will not quietly pretend those guarantees exist.

## How Koan compares in 2025–2026

| Stack | What it optimizes for | How Koan differs |
|---|---|---|
| **ASP.NET Core + Aspire + `Microsoft.Extensions.AI` + MCP C# SDK** | Unopinionated wire primitives and container orchestration. | You still wire `DbContext`, repositories, tenant filters, vector sync, auth parity, and duplicate MCP tool handlers. Koan runs *inside* ASP.NET Core and compiles those conventions once from `Entity`. |
| **Wolverine (+ Marten)** | Terse .NET vertical slices and CQRS/message pipelines over PostgreSQL/Marten. | Koan stays store-portable across 12+ relational/document/vector backends and unifies REST + MCP + tenancy + `[Pii]` crypto + Canon intake + multimodal `IAiWork` (`Understand<T>`, `Verify`, `AiImage`, `AiAgent`, `AiPlaybook`). |
| **ABP Framework** | Modular enterprise layering with multi-project DDD/EF Core scaffolding. | Koan avoids 6–8 project ceremony and keeps domain models compact enough for solo developers, small teams, and LLM coding agents to hold in one context window. |
| **Encore (`Encore.ts` / `Encore.go`)** | Declarative backend infra primitives and local tracing in TypeScript/Go. | Koan brings comparable developer speed to `.NET 10` with NativeAOT support, `[Pii]` field encryption, Canon record reconciliation, dual HTTP+MCP governance, and System-1/2 AI verification. |
| **Convex** | Hosted reactive TypeScript backend and integrated document DB. | Hosted proprietary cloud lock-in; Koan delivers single-file to multi-tenant productivity on sovereign, self-hosted `.NET 10` over standard databases you control. |

## It can join an application already in motion

Koan does not need to own the whole system. Add `AddKoan()` to an existing ASP.NET Core host,
introduce one `Entity` at a useful boundary, and leave the rest alone.

Existing middleware, controllers, EF Core models, repositories, SDK clients, authentication, and
deployment topology can remain exactly where they are. Adopt another Koan capability only after the
first one earns its place.

[See incremental adoption in an existing ASP.NET Core application.](../getting-started/adopt-existing-app.md)

## Who owns what

Koan is an application framework, not a deployment platform.

| Koan makes easier | Your application and platform still own |
|---|---|
| Compiling referenced capabilities, `EntityDescriptor` member tables and `AiWorkRegistry` once | Choosing which capabilities belong in the application |
| Selecting an eligible provider via `Koan:Providers` and explaining the choice | Provider configuration, deliberate overrides, and acceptable guarantees |
| Entity persistence, API, access, tenancy, work, AI, and MCP conventions | Domain rules, workflows, prompts, and integration contracts |
| Health, runtime facts, `AiReceipt` traces, and actionable startup failures | SLOs, scaling, credentials, networks, and incident response |
| Supported authentication, `[Access]`, scope-dimension isolation, and `[Classified]` crypto | Trust design, entitlements, exposed operations, and compliance |
| Provider behavior that Koan explicitly documents | Backups, restore testing, retention, RPO/RTO, and disaster recovery |

Docker, Aspire, Kubernetes, databases, brokers, model runtimes, and identity providers keep doing
their jobs. Koan connects application intent to them; it does not become them.

When several instances run, local SQLite and local files remain local to each instance. External
providers may give instances shared reach, but those services still own consistency, availability,
backup, and failover. Background work remains at-least-once, so handlers must be idempotent.

## Look behind the magic

The small code does not require blind trust. A running Koan application can tell you which modules and
providers became active, why they were selected, whether their dependencies are ready, what each AI
step spent (`AiReceipt`), and whether the referenced composition has drifted (`koan.lock.json`).

That visibility is there for development, tests, architecture review, and operations—not as homework
before someone writes their first Entity.

## Keep exploring

- [See what Koan can do today](../reference/what-works.md)
- [Bring Koan into an existing application](../getting-started/adopt-existing-app.md)
- [Read the design principles](principles.md)
- [Review how capabilities extend Entities](entity-semantics-contract.md)
- [Check the NativeAOT deployment boundary](../reference/operations/native-aot.md)
- [Test and inspect an application](../reference/operations/index.md)
- [Plan external infrastructure](../reference/operations/external-topology.md)
- [Check exact package and support status](../reference/product-surface.md)
