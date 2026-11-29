---
type: GUIDE
domain: framework
title: "Koan v2.1 Epic — Cloud Completeness, Paradigm-Agnostic Brownfield, Live Frontier AI & Scale Proof"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-11-28
framework_version: v2.0
validation:
  date_last_tested: 2026-11-28
  status: reviewed
  scope: orchestration-ready multi-track epic for autonomous agent teams
---

# Epic: Koan v2.1 — Market-Capture, Paradigm-Agnostic Brownfield & Cloud Completeness

- **Protected Baseline Commit (Rollback Anchor):** `b3454e3ec` (`arch/greenfield-v2` — Waves 1–20 certified, `99/99` packages structurally ready, `78` core/sample test suites / `6,464` tests green).
- **Live Execution Ledger:** [PROGRESS.md](PROGRESS.md)
- **Copy-Paste Agent Starter Prompts:** [ORCHESTRATOR-PROMPT.md](ORCHESTRATOR-PROMPT.md)
- **Contributor Law:** [CLAUDE.md](../../../CLAUDE.md) · [AGENTS.md](../../../AGENTS.md) · [docs/MEMORY.md](../../MEMORY.md)

---

## 0. Non-Negotiable Guardrails for All Orchestrators & Worker Models

Every coordinator and worker agent executing this Epic **MUST** obey these rules without exception. Violating any rule invalidates the track and requires `git reset --hard` to the previous track checkpoint:

1. **Serialized Build & Test Law (`docs/MEMORY.md`):**
   - **NEVER** run two `dotnet` or MSBuild/PowerShell build/test processes concurrently in the same workspace.
   - Worker agents doing parallel edits **MUST NOT** call `dotnet build` or `dotnet test`; only the single serialized Verifier/Coordinator runs builds and tests after parallel file-disjoint editors finish.
   - **NEVER** pass `--no-incremental`. Always pass `-p:NuGetAudit=false` on direct `dotnet build` invocations.
   - Always clean `samples/**/.koan` runtime directories before running `green-ratchet.ps1` or `git status`.
2. **Spine-First Over Adapter Duplication:**
   - If a capability applies to relational databases, implement it once in `Koan.Data.Relational` (`RelationalRepositoryBase` + dialect hooks) so all 7 SQL adapters (`Sqlite`, `Postgres`, `Cockroach`, `MySql`, `SqlServer`, `Firebird`, `DuckDb`) inherit it.
   - If a capability applies to all entities, implement it in `Koan.Data.Core` (`EntityShapeRegistry`, `EntityScope<T>`, pipeline contributors) so all 14 adapters inherit it.
3. **Binary ApiCompat & NativeAOT Law:**
   - `Microsoft.NET.ApiCompat.ValidatePackage` runs at Pack and is currently switched off (`KoanHasPublishedBaseline`, see `docs/MEMORY.md` 2026-08-22), so additive discipline is held by review until it is re-enabled. **NEVER** append optional parameters to existing public methods or constructors — always add a new method/constructor overload.
   - **ZERO** `MetadataToken` or `dynamic` in `src/` (`aot-lint` leg `F` enforces this across all `src/**/*.cs`).
   - Application/sample entities and controllers use `public class X : Entity` (never CRTP `Entity<T>` unless custom `TKey`, never `sealed` on sample entities/controllers, always `await app.RunAsync();`).
4. **Truthful Claims & Documentation Gate:**
   - Every new architectural seam requires an ADR in `docs/decisions/` (`DATA-0183+`, `AI-0047+`, `STOR-0013+`, `WEB-0095+`) registered in `docs/decisions/index.md`.
   - Never promote a package in `product/claims.json` without executable test evidence wired into its `evidence` array and verified via `dotnet run --project tools/Koan.Packaging -- product-surface`.
   - Escape literal dollar signs as `\$` in Markdown prose outside backticks.
5. **One Atomic Git Commit Per Track:**
   - Complete **one Track at a time** (`T1` → `T2` → `T3` → `T4` → `T5` → `T6` → `T7`), pass `pwsh -NoProfile -File scripts/green-ratchet.ps1 -CoreOnly -FullDocs`, update [PROGRESS.md](PROGRESS.md), and create a single conventional commit (`feat(...): ... (v2.1 T<N>)`) so any misstep can be reverted cleanly without losing prior tracks.

---

## Track Overview & Dependency Order

| Track | Outcome | Primary Owners | Depends On |
|---|---|---|---|
| **T1** | **AWS Emulator Harness, `Storage.Connector.S3` Graduation (`99/99` Assessed) & AWS Family Seed (`DynamoDb`)** | `Koan.Testing.Containers`, `Koan.Storage.Connector.S3`, `Koan.Aws` (optional shared config), `Koan.Data.Connector.DynamoDb` | Baseline |
| **T2** | **Frontier Cloud AI (`OpenAI`, `Anthropic`, `Gemini`) + `GLM` Dual-Tier Conformance & Graduation** | `Koan.AI`, `OpenAI`, `Anthropic`, `Gemini`, `AI.Web`, `scripts/verify-ai-live.ps1` | Baseline |
| **T3** | **Storage Overlays: Brownfield Columns Layout (`StorageLayout.Columns`, explicit opt-in), Read-Only Storage, Schema Investigation & Columns-Source Cutover** (as accepted in `DATA-0183`; ships as `T3a` then `T3b`) | `Koan.Data.Abstractions`, `Koan.Data.Relational`, `Koan.Data.Cutover`, `Koan.Mcp` | Baseline |
| **T4** | **Outcome-First, Agent-Assisted Discovery ("Needs, Not Packages")** | `docs/recipes/`, `docs/reference/capability-map.md`, `llms.txt`, `Koan.Web.Admin` (`/_koan`), `.agents/skills/koan/` | T1–T3 |
| **T5** | **Reproducible Performance Benchmarks & Multi-Replica Contention/Soak Suite** | `benchmarks/Koan.Benchmarks/`, `tests/Suites/Integration/Scale/`, `docs/reference/operations/` | T1–T3 |
| **T6** | **Thin SPA Frontend Ergonomics for `/_koan/client.mjs` (Vite, TS, React, Vue & Svelte)** | `Koan.Web`, `docs/recipes/connect-spa-frontends.md`, `tests/Suites/Web/` | Baseline |
| **T7** | **"60-Second Showstopper" Paradigm-Agnostic & Agent-Native Showcase** | `samples/`, `docs/guides/`, `README.md` | T1–T6 |

---

## Detailed Track Specifications

### Track 1 (`T1`) — AWS Emulator Harness, `Storage.Connector.S3` Graduation & AWS Adapter Foundation

#### Strategic Context
`Sylin.Koan.Storage.Connector.S3` is currently the **single `unassessed` package** out of 99 packages in `product-surface.md`. Amazon released the official Rust-based **AWS Emulator** (API-model-driven local HTTPS emulator writing local certs/credentials under `~/.aws/emulator/<port>/`, supporting **S3** and **DynamoDB** without cloud accounts or license tokens, unlike gated LocalStack tiers or retired MinIO community Docker Hub builds). This unlocks both `Storage.Connector.S3` graduation and a cohesive AWS connector family.

#### Requirements & Deliverables
1. **ADR `STOR-0013`:** Document the AWS local-discovery + emulator conformance contract (`AWS Emulator` primary container/local fixture, S3-compatible path-style & virtual-host addressing, `~/.aws/emulator/` Development auto-discovery when explicitly enabled or unconfigured in Development, never overriding explicit `Koan:Storage:Profiles:*` or `AWS_*` production credentials).
2. **Container & Local Emulator Fixture (`Koan.Testing.Containers`):**
   - Add `AwsEmulatorFixture` in `src/Koan.Testing.Containers/` (supporting the official AWS Emulator container image, with graceful skip/fail-closed behavior matching existing `Postgres`/`Mongo`/`Redis` container fixtures when Docker or the local `aws-emulator` binary is unavailable, PLUS an in-process S3 wire-protocol contract harness for the Docker-free `-CoreOnly` ratchet leg).
3. **Harden & Graduate `Sylin.Koan.Storage.Connector.S3` (`src/Connectors/Storage/S3/`):**
   - Audit `S3StorageProvider` against all `IStorageService` / `BlobRef` / `ITryPresignStorage` contracts:
     - Put, Get, Stream, `Range` reads (`206`-equivalent partial streams), `Stat` (ETag, ContentType, Size), `List` with pagination, `Delete`, same-provider `Copy`, and `TryPresignReadAsync` / `TryPresignWriteAsync`.
     - Verify multi-tenant `Tenant.Use(...)` prefix isolation (`DataAxis.AssertNoLeak` equivalent for storage keys) and `BlobRef` post-commit orphan GC (`STOR-0012`).
     - Ensure Development auto-discovery can detect a running local AWS Emulator (`~/.aws/emulator/`) when no explicit endpoint is configured, recording redacted provenance in `/.well-known/Koan/facts`.
   - Add `tests/Suites/Storage/Koan.Storage.Connector.S3.Tests/` covering wire-level S3 protocol conformance (hermetic local HTTP S3 wire oracle for `-CoreOnly` + `[Trait("Category", "Container")]` live AWS Emulator suite).
   - Add product claim `s3-object-storage` (`supported-extension`) in `product/claims.json`, remove `— **not assessed**` from `docs/reference/capability-map.md` and `docs/recipes/entity-files.md`, and regenerate `product-surface.md` (`99/99` packages claim-owned, **`0` `unassessed`** among existing 99!).
4. **Seed AWS Data Adapter (`Sylin.Koan.Data.Connector.DynamoDb`) via `koan-create-adapter` Skill:**
   - Follow `.agents/skills/koan-create-adapter/SKILL.md` strictly to scaffold `src/Connectors/Data/DynamoDb/Koan.Data.Connector.DynamoDb.csproj` (`PackageId: Sylin.Koan.Data.Connector.DynamoDb`) + `README.md` + `TECHNICAL.md` + `tests/Suites/Data/Connector.DynamoDb/`.
   - Share endpoint/credential/emulator discovery primitives cleanly (either via small internal source-shared helpers or an inert `Koan.Aws.Abstractions` contract — do NOT bloat `Sylin.Koan.App`).
   - Land `DynamoDb` with truthful maturity (`supported-extension` ONLY if full `EntityConformanceSpecs` + AWS Emulator DynamoDB tests pass end-to-end; otherwise `unassessed` per `koan-create-adapter` law). Ensure `Koan.Packaging quality` reports `0 repair, 0 review` across all packages.

#### Acceptance Criteria (`T1`)
- `Sylin.Koan.Storage.Connector.S3` is `supported-extension` in `docs/reference/product-surface.md` backed by passing `Koan.Storage.Connector.S3.Tests`.
- `Koan.Packaging quality` reports `0 repair, 0 review`.
- `pwsh -NoProfile -File scripts/green-ratchet.ps1 -CoreOnly -FullDocs` passes all 9 legs.

---

### Track 2 (`T2`) — Frontier Cloud AI (`OpenAI`, `Anthropic`, `Gemini`) + `GLM` Conformance & Graduation

#### Strategic Context
Today `Sylin.Koan.AI.Connector.OpenAI`, `Anthropic`, `Gemini`, and `Sylin.Koan.AI.Web` sit at `demonstrated` while local AI sits at `supported-extension`. The project owner also has active API grants for **OpenAI, Anthropic (Claude), Google Gemini, and GLM (Zhipu AI / Z.ai)**. We need **two-tier verification**:
1. **Deterministic Wire-Protocol Conformance Suites** (hermetic recorded/mocked HTTP wire servers exercising real SSE chunks, tool-call loops, JSON Schema structured output, vision/PDF multimodal payloads, embeddings, `429`/`503` retry-after backoff, and corrective auth errors) that run in every CI/`green-ratchet` execution with zero network/keys.
2. **Opt-In Live Grant Verification & Cassette Recorder (`scripts/verify-ai-live.ps1`)** that reads `OPENAI_API_KEY`, `ANTHROPIC_API_KEY`, `GEMINI_API_KEY`, and `GLM_API_KEY` (from environment variables or gitignored `local/.env.ai` — **NEVER commit API keys or raw unredacted headers!**) to run live smoke + conformance checks and optionally refresh sanitized wire fixtures.

#### Requirements & Deliverables
1. **ADR `AI-0047`:** Document dual-tier frontier AI certification (hermetic wire-protocol conformance for CI graduation + opt-in live provider certification + first-class OpenAI-compatible named provider presets starting with **GLM / Zhipu AI**).
2. **First-Class GLM (Zhipu AI / Z.ai) Support on `Sylin.Koan.AI.Connector.OpenAI` (or dedicated preset):**
   - Support declarative configuration `Koan:Ai:Glm:ApiKey` / `GLM_API_KEY` (and `ZHIPU_API_KEY` alias) with canonical default base URL (`https://open.bigmodel.cn/api/paas/v4/` or configurable Z.ai global endpoint `https://api.z.ai/api/paas/v4/`), default chat/vision/embedding model mappings (e.g., `glm-4.5` / `glm-4-plus`, `embedding-3`), capability advertisement in `GET /ai/sources` and `/.well-known/Koan/facts`, and source-targeted routing (`Ai.Chat(..., source: "glm")`).
3. **Wire-Protocol Conformance Suites (`tests/Suites/AI/Connectors/`):**
   - Add dedicated deterministic HTTP transport conformance tests for:
     - `OpenAI` + `GLM` preset: Chat, SSE streaming (`ChatStream`), tool-calling multi-turn loop, strict JSON Schema structured output (`Ai.Prompt<T>`), embeddings, `429` `Retry-After` handling, and `401` corrective Problem/diagnostic failure.
     - `Anthropic`: Messages API, SSE `content_block_delta` streaming, tool_use / tool_result round-trip, structured output, prompt-cache header emission, and `overloaded_error` / `429` handling.
     - `Gemini`: `generateContent` & `streamGenerateContent`, function calling, `responseSchema` structured output, `embedContent`, multimodal inline data, and error mapping.
     - `Koan.AI.Web`: Full HTTP projection conformance (`/ai/chat`, `/ai/embed`, `/ai/sources`, `/ai/sources/select`, authorization/redaction checks).
4. **Live API Grant Harness (`scripts/verify-ai-live.ps1`):**
   - PowerShell script that loads env vars (or `local/.env.ai` if present), detects which of `[OpenAI, Anthropic, Gemini, GLM]` keys are set, runs `[Trait("Category", "LiveAi")]` integration specs sequentially against live endpoints (bounded low-token prompts: `< 200` tokens per test!), prints a clean provider pass/latency/model receipt table, and supports `-RecordSanitizedFixtures` (stripping all auth headers, org IDs, and IPs).
   - Ensure `local/.env.ai` is covered by `.gitignore` (note `local/` is already gitignored; verify via `git check-ignore`).
5. **Product Claims Graduation (`product/claims.json`):**
   - Upgrade `hosted-and-generative-ai-providers` (or splithosted cloud vs local ComfyUI if appropriate so every package has exact evidence) and `ai-prompt-and-http-projection` from `demonstrated` to `supported-extension` once all wire-protocol conformance suites pass.
   - Update `docs/reference/ai/index.md`, `src/Connectors/AI/OpenAI/README.md` (documenting `GLM` configuration), and regenerate `product-surface.md`.

#### Acceptance Criteria (`T2`)
- `OpenAI` (including `GLM` preset), `Anthropic`, `Gemini`, and `AI.Web` pass deterministic wire-protocol conformance suites in `-CoreOnly`.
- `scripts/verify-ai-live.ps1` runs cleanly (reporting skipped/ready status when keys are absent, and executing live prompts when keys are supplied).
- `product-surface.md` reflects `supported-extension` with zero drift.
- `pwsh -NoProfile -File scripts/green-ratchet.ps1 -CoreOnly -FullDocs` passes all 9 legs.

---

### Track 3 (`T3`) — Paradigm-Agnostic Brownfield Relational Ergonomy & Cross-Paradigm Cutover

> **Superseded by [DATA-0183](../../decisions/DATA-0183-storage-overlays-columns-layout-read-only-and-schema-investigation.md) (accepted 2026-11-29).**
> The text below is the original brief and is kept as written. Where it disagrees with the ADR or with the
> [T3 contract](t3-design/README.md), those win. In particular: there is no `Auto` layout (the Columns layout is an
> explicit opt-in on `[Storage]` or on the source); the verb is `TEntity.Schema.Investigate` with no `Async` suffix;
> `[Timestamp]` is a save stamp, not a concurrency token; and the track ships as `T3a` then `T3b`.

#### Strategic Context
Koan's core philosophical advantage is **complete paradigm agnosticism**: a 15-year EF Core / SQL Server veteran and a MongoDB document developer write the **exact same `Entity` code** (`Todo.Where(...)`, `.Select(...)`, `.Sum(...)`, `EntityContext.Atomic(...)`), and an entire legacy SQL Server app can cut over to MongoDB or PostgreSQL without rewriting business logic.

Currently, `Koan.Data.Relational` (`RelationalRepositoryBase`) assumes Koan's greenfield hybrid table layout (`Id` + `Json` document column + projected scalar columns). Legacy brownfield relational tables created by EF Core, Dapper, or DBAs have **pure flat-column schemas** (native columns like `customer_id`, `email`, `created_utc`, `total_cents` — **no `Json` metafield column**). Adding **Flat-Column / Auto Schema Ergonomy** + **Schema Investigation** at the `Koan.Data.Relational` spine unlocks instant brownfield adoption across all 7 SQL connectors AND instant SQL-to-Document migration via `Koan.Data.Cutover`.

#### Requirements & Deliverables
1. **ADR `DATA-0183`:** *"Paradigm-Agnostic Relational Storage Layouts (`Auto`, `Document`, `Columns`), Brownfield Schema Investigation, and Cross-Paradigm Cutover."*
2. **Declarative & Auto-Detected Flat-Column Layout (`Koan.Data.Abstractions` + `Koan.Data.Relational`):**
   - Introduce `[StorageLayout(RelationalLayout.Auto | RelationalLayout.Document | RelationalLayout.Columns)]` (and `[Column("legacy_col_name")]` / standard `System.ComponentModel.DataAnnotations.Schema.ColumnAttribute` respect in `EntityShapeRegistry`!).
   - **Greenfield default (`Auto` on an absent table):** Preserves existing hybrid `Id + Json + projected columns` behavior (100% backward-compatible with all existing tests).
   - **Brownfield `Auto` detection (table already exists in SQLite / Postgres / MySQL / SQL Server / Cockroach / Firebird / DuckDB *without* a `Json` column) OR explicit `RelationalLayout.Columns`:**
     - `RelationalRepositoryBase` reads and writes `Entity` scalar/enum/nullable/DateTimeOffset/Guid/JSON-value properties **directly to native table columns** (respecting `[Column("...")]`, `[RenamedFrom("...")]`, snake_case / PascalCase case-insensitive catalog column matching), **without requiring or creating a `Json` envelope column**!
     - Full support for CRUD (`Get`, `Save`, `SaveBatch`, `Remove`), `Where(...)` filter pushdown, `.Sort(...)`, `.Page(...)`, `.Select(...)` projections, `IAggregateRepository` (`Count`, `Sum`, `Avg`, `Min`, `Max`), optimistic concurrency (`[Timestamp]` / rowversion / ETag column), and `[Classified]` AES-GCM string column transforms!
     - Emit runtime fact `koan.data.relational.layout.<entity> = columns | document` (and report unmapped DB columns or missing entity properties clearly in startup facts / corrective diagnostics rather than silent data loss).
3. **Brownfield Schema Investigation Surface (`TEntity.Schema.Investigate` + Studio / MCP Inspector):**
   - Add `Data<TEntity, TKey>.Schema.InvestigateAsync(CancellationToken ct = default)` (and `TEntity.Schema.Investigate(ct)` on `Entity`) returning a structured `SchemaInvestigationReport`:
     - Detected store paradigm (`RelationalFlatColumns`, `RelationalDocument`, `DocumentStore`, `KeyValue`),
     - Physical table/collection name, primary key column/type,
     - Matched property ↔ column mappings, unmapped physical columns (with suggested C# property snippets!), and type-ergonomy warnings.
   - Expose read-only Development inspection in `GET /_koan/studio/schema` (and optional `Koan.Mcp.Operations` read-only tool `koan_schema_investigate` when enabled) so a coding agent pointed at a legacy SQL database can inspect existing tables and generate matching `Entity` classes automatically!
4. **Universal Cross-Paradigm Cutover (`Sylin.Koan.Data.Cutover`):**
   - Extend `Koan.Data.Cutover` verification & support matrix so a brownfield **Flat-Column SQLite or SQL Server** source cuts over cleanly to **MongoDB** or **PostgreSQL** (and vice versa!) with canonical logical equivalence verification, proving the *"migrate a legacy SQL app to MongoDB in a flash"* promise with executable tests!
5. **Documentation & Recipe:**
   - Add recipe `docs/recipes/adopt-and-migrate-legacy-databases.md` (registered in `docs/recipes/index.md` and `docs/reference/capability-map.md`, synced into `.agents/skills/koan/references/recipes-snapshot.md`) showing:
     1. Connecting an `Entity` to an existing EF Core / legacy flat-column SQL table with zero `Json` column migration,
     2. Running `Schema.Investigate` to verify column binding,
     3. Cutting over live data from flat-column SQL to MongoDB or PostgreSQL without changing a single controller, query, or MCP tool.

#### Acceptance Criteria (`T3`)
- Legacy pre-created SQLite (and relational dialect) tables with **no `Json` column** pass full `Entity` CRUD, `Where`, `Select`, `Sum`/`Count`, `[Column]` mapping, and `Cutover` to a document/target store.
- Zero regressions across existing greenfield `Document` layout suites.
- `pwsh -NoProfile -File scripts/green-ratchet.ps1 -CoreOnly -FullDocs` passes all 9 legs.

---

### Track 4 (`T4`) — Outcome-First, Agent-Assisted Discovery ("Needs, Not Packages")

#### Strategic Context
Shipping `99+` NuGet packages is an architectural strength (granular pay-for-play NativeAOT composition), NOT a menu a human developer should have to memorize. Developer perception must shift from **"Which of 99 `Sylin.Koan.*` packages do I install?"** to **"Tell your coding agent the business outcome you need; Koan's self-describing recipes, Studio, and capability map compose the exact packages automatically."**

#### Requirements & Deliverables
1. **Outcome-First Front Door (`README.md`, `docs/index.md`, `docs/getting-started/overview.md`):**
   - Frame Koan around **Business Needs + One Starter Bundle (`Sylin.Koan.App`)** + **Paradigm-Agnostic Portability**.
   - Organize `docs/reference/capability-map.md` with a clear **"Outcome Quick-Router (Start Here)"** grouping needs into 8 plain-English intents (*Store & Query Data*, *Adopt or Cut Over Legacy Databases*, *Search by Keyword or Meaning*, *Add Workflows, Jobs & Outbox*, *Protect Identity, Tenants & Sensitive Fields*, *Add AI & Durable Agents*, *Store Files & Media*, *Expose APIs, Live Clients & Analytics*), distinguishing **Recommended Default Stack** from **Additional Supported Engines** so newcomers never feel overwhelmed.
2. **Machine-Readable Outcome Manifest (`/.well-known/Koan/capabilities` or Studio Catalog + `koan.outcomes.json`):**
   - Generate a deterministic, build-verified `docs/reference/outcomes.json` from `docs/recipes/*.md` + `product/claims.json` (via `tools/Koan.Packaging`) mapping natural-language need tags → recipe URI → exact package IDs → required config keys → verification command.
   - Surface an interactive **"Capabilities & Needs"** tab in `GET /_koan` Development Studio (`Koan.Web.Admin`) that shows:
     - Currently active capabilities in this app (from `IKoanRuntimeFacts` / `koan.lock.json`), and
     - Copyable 1-line `dotnet add package` / agent prompts for unreferenced outcomes (e.g., *"Need cloud file storage? Add `Sylin.Koan.Storage.Connector.S3` — see recipe `entity-files.md`"*).
3. **Agent Skill Synchronization (`.agents/skills/`):**
   - Update `.agents/skills/koan/SKILL.md` and regenerate skill reference snapshots so any agent (Claude Code, Cursor, Codex, Antigravity, Copilot) translates user outcome requests directly through the updated recipes + `capability-map.md`, including AWS Emulator S3, GLM/Frontier AI, and Brownfield Flat-Column SQL adoption.
   - Verify via `pwsh -NoProfile -File scripts/skills-verify.ps1 -Structure`.

#### Acceptance Criteria (`T4`)
- `Koan.Packaging` validates outcome-to-claim-to-recipe links with zero broken targets.
- `GET /_koan` Studio renders active capabilities + outcome catalog cleanly (covered by `Koan.Web.Admin.Tests`).
- `public-docs-lint.ps1`, `docs-lint.ps1 -ValidateToc`, and `skills-verify.ps1 -Structure` pass with `0` errors.

---

### Track 5 (`T5`) — Reproducible Performance Benchmarks & Multi-Replica Contention/Soak Suite

#### Strategic Context
Senior .NET architects require published overhead numbers and multi-pod contention proof before standardizing on a framework.

#### Requirements & Deliverables
1. **Benchmark Suite (`benchmarks/Koan.Benchmarks/Koan.Benchmarks.csproj`):**
   - BenchmarkDotNet harness (`ShortRun` CI-verifiable mode + full report mode, excluded from NuGet packing: `<IsPackable>false</IsPackable>`) measuring throughput (`ops/sec`), mean/p95/p99 latency, and allocated bytes/op across:
     1. **CRUD & HTTP Pipeline:** Raw ASP.NET Core Minimal API + SQLite ADO/Dapper baseline vs. `EntityController<T>` + `WirePolicy` (`[Pii]` redaction + `ETag`).
     2. **Query & Projection:** `Entity.Where(...).Select(...)` pushdown vs. full entity hydration on SQLite (Document layout vs. `T3` Flat-Column layout).
     3. **Search:** `[Searchable]` SQLite FTS5 BM25 vs. portable `Bm25Scorer` over 10,000 rows, plus SIMD `InMemory` vector k-NN (`1,536` dims).
     4. **Startup & Footprint:** JIT cold start vs. `dotnet publish /p:PublishAot=true` binary size & cold-start time to first `200 OK`.
   - Add `scripts/run-benchmarks.ps1` that executes the suite sequentially and writes a reproducible Markdown/JSON summary artifact.
2. **Multi-Replica Contention & Soak Integration Suite (`tests/Suites/Integration/Concurrency/Koan.Tests.MultiNodeContention.csproj`):**
   - Spin up **4 independent `ServiceProvider` / `KoanIntegrationHost` replicas** sharing one physical SQLite WAL database (and parameterized for PostgreSQL/Redis when container suites run) simultaneously executing:
     - **Concurrent Startup Schema Provisioning:** 4 hosts booting at the exact same barrier (`TaskCompletionSource`) against an empty DB — assert zero `table already exists` / DDL race crashes.
     - **Transactional Outbox Lease-CAS Contention:** 200 `.Emits(...)` + `.Enqueue<TJob>(...)` mutations committed across 4 hosts with `KoanOutboxSweeper` active on all 4 — assert **exact-once job enqueue** and zero lost or permanently wedged outbox entries, including simulated mid-lease host crash recovery!
     - **Optimistic Concurrency & State Machine Races:** 20 parallel callers racing `POST /{id}/approve` on the same `Entity` — assert **exactly 1 `200 OK`** and **19 deterministic `409 Conflict`** responses.
3. **Published Operations Reference (`docs/reference/operations/performance-and-scale.md`):**
   - Record real measured numbers from `scripts/run-benchmarks.ps1` and the 4-replica contention guarantees, registered in `docs/toc.yml` and `llms.txt`.

#### Acceptance Criteria (`T5`)
- `Koan.Tests.MultiNodeContention` runs deterministically in `< 15s` inside `green-ratchet.ps1` (`0` flakes across 3 consecutive runs).
- `scripts/run-benchmarks.ps1 -Smoke` completes with `0` errors and populates real measured metrics in `docs/reference/operations/performance-and-scale.md`.
- `pwsh -NoProfile -File scripts/green-ratchet.ps1 -CoreOnly -FullDocs` passes all 9 legs.

---

### Track 6 (`T6`) — Thin SPA Frontend Ergonomics for `/_koan/client.mjs` (Vite, TS, React, Vue & Svelte)

#### Strategic Context
`GET /_koan/client.mjs` and `/_koan/client.d.ts` already give zero-build browser apps typed CRUD, commands, transitions, auto `If-Match` concurrency, `Idempotency-Key`, and `live()` SSE auto-merging. Modern SPA teams using Vite + TypeScript + React/Vue/Svelte need a frictionless 5-line bridge so external dev servers get full IntelliSense and reactive state hooks without codegen CLI bloat.

#### Requirements & Deliverables
1. **ADR `WEB-0095`:** *"Framework-Agnostic Reactive Store Primitives & Vite/TypeScript Dev Ergonomics in `/_koan/client.mjs`."*
2. **Reactive Store Primitive in `KoanClientSurfaceBuilder` (`src/Koan.Web/`):**
   - Enhance generated `/_koan/client.mjs` + `/_koan/client.d.ts` (preserving 100% backward compatibility with existing `createKoanClient` & `live()` specs!) with a tiny, zero-dependency **universal observable store contract** (`subscribe` + `getSnapshot`):
     - `client.<entities>.watch(params?)`: returns `{ subscribe(listener), getSnapshot(), refresh(), mutateOptimistic(...) }` implementing **both** React 18/19's `useSyncExternalStore(store.subscribe, store.getSnapshot)` signature **and** Svelte's `$store` readable store contract out of the box!
     - Means React (`useSyncExternalStore(todos.watch().subscribe, todos.watch().getSnapshot)`), Svelte (`$todosStore`), and Vue (`useSyncExternalStore` / `shallowRef` 4-line adapter) get live SSE-synced collections with **zero framework-specific npm packages**!
   - Add `?saveTypes=1` or a 1-command helper snippet (`curl -s http://localhost:5000/_koan/client.d.ts > src/koan-client.d.ts` + Vite proxy config) documented directly in `/_koan` Studio's **Client SDK** panel.
3. **Tests & Recipe (`docs/recipes/connect-spa-frontends.md`):**
   - Extend `LiveTypedWebClientSpec.cs` in `tests/Suites/Web/Koan.Web.OpenApi.Tests/` to verify `.watch()` (`subscribe`, `getSnapshot`, SSE live patch update, and cleanup) in both `.mjs` and `.d.ts`.
   - Author `docs/recipes/connect-spa-frontends.md` showing exact, copy-pasteable Vite + TypeScript setup for **React 19 (`useSyncExternalStore`)**, **Svelte 5**, and **Vue 3**, registered in `docs/recipes/index.md`, `capability-map.md`, and skill snapshots.

#### Acceptance Criteria (`T6`)
- `LiveTypedWebClientSpec` verifies `watch()` store semantics and `.d.ts` TypeScript declarations.
- `docs/recipes/connect-spa-frontends.md` passes `public-docs-lint.ps1` and `docs-lint.ps1`.
- `pwsh -NoProfile -File scripts/green-ratchet.ps1 -CoreOnly -FullDocs` passes all 9 legs.

---

### Track 7 (`T7`) — "60-Second Showstopper" Paradigm-Agnostic & Agent-Native Showcase

#### Strategic Context
Tie Tracks `T1`–`T6` into one unforgettable, reproducible demonstration that proves Koan's category-defining thesis in 60 seconds: **one agnostic `Entity` domain model operating seamlessly across brownfield flat-column SQL, document stores, hybrid BM25+Vector search, PII redaction, state machines, governed MCP tools, and live reactive web UI.**

#### Requirements & Deliverables
1. **Showcase Walkthrough & Executable Proof (`samples/journeys/ParadigmShift/` or `GardenCoop` Showstopper Mode + Golden-Path Spec):**
   - Demonstrate a realistic domain (e.g., a legacy flat-column SQL `Order` / `Ticket` table with zero `Json` column alongside `[Searchable]`, `[Pii]`, `Lifecycle.States`, and `[Mcp]`):
     1. Boots with bare `builder.Services.AddKoan();` against a pre-existing SQLite flat-column schema (`T3` `Schema.Investigate` confirms native column binding),
     2. Projects REST, OpenAPI 3.1, `POST /{id}/{verb}` transitions, BM25 search, `[Pii]` wire redaction, `GET /_koan` Studio, `/_koan/client.mjs` (`watch()`), and governed MCP tools,
     3. Executes live `Koan.Data.Cutover` into a Document-oriented target store and continues serving the exact same HTTP + MCP + Search queries without changing one line of application code!
   - Add an automated golden-path integration test under `tests/Suites/Samples/` proving the entire 3-act sequence in `< 3` seconds!
   - Add a concise `SHOWSTOPPER.md` / guide script (60-second terminal + browser walkthrough) for recording launch demos.
2. **Final Release Readiness Sweep:**
   - Run `Koan.Packaging quality` (`100%` structurally ready, `0` repair, `0` review) and `Koan.Packaging product-surface --check`.
   - Clean all `samples/**/.koan` runtime directories.
   - Run full `pwsh -NoProfile -File scripts/green-ratchet.ps1 -CoreOnly -FullDocs` + NativeAOT publish smoke test on `templates/koan-web`.

#### Acceptance Criteria (`T7`)
- Golden-path sample spec passes 100%.
- All 9 legs of `green-ratchet.ps1 -CoreOnly -FullDocs` pass with `0` warnings and `0` errors.
- [PROGRESS.md](PROGRESS.md) marks `T1`–`T7` complete with commit SHAs recorded for Principal Review.
