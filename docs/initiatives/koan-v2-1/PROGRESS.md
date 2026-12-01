---
type: GUIDE
domain: framework
title: "Koan v2.1 Live Execution Ledger"
audience: [maintainers, ai-agents]
status: current
last_updated: 2026-12-01
framework_version: v2.0
validation:
  date_last_tested: 2026-12-01
  status: reviewed
  scope: live track-by-track state ledger and rollback checkpoints
---

# Koan v2.1 Live Execution Ledger

> **Authority:** Update this file at the end of every Track **before** creating that Track's atomic commit so `git log` and `PROGRESS.md` stay 1:1 aligned. Read [README.md](README.md) for full requirements and guardrails.

## Protected Baseline

- **Branch:** `arch/greenfield-v2` (or dedicated branch `feat/koan-v2-1` branched from baseline)
- **Pre-Epic Baseline Commit:** `b3454e3ec` (`feat(samples): convert all 12 samples & sample tests to Koan 2.0 Waves 1-19 standards (Wave 20)`)
- **Baseline Health:** `Koan.sln` `0` warnings / `0` errors; `99/99` packages structurally ready; `59` claims; `78` core/sample suites (`6,464` passed, `0` failed).

---

## Track Status Table

| Track | Title | Status | ADR(s) | Commit SHA | Suites / Tests | Notes / Blockers |
|---|---|---|---|---|---|---|
| **T1** | AWS Emulator Harness, `Storage.Connector.S3` Graduation & `DynamoDb` Seed | `done` | `STOR-0013` | `33196e590` | Ratchet `-CoreOnly -FullDocs` 9/9: `80` suites, `6,634` passed, `28` skipped, `0` failed. New: S3 hermetic `108`; DynamoDb hermetic `46`. Container lane (run separately): S3 on AWS Emulator `35`; DynamoDb on AWS Emulator `32` passed / `4` shared-kit skips; fixture `17` | `S3` is `supported-extension` (claim `s3-object-storage`); `DynamoDb` ships **not assessed**. `100` packages, `60` claims, `0` repair / `0` review |
| **T2** | Frontier Cloud AI (`OpenAI`, `Anthropic`, `Gemini`) + `GLM` Conformance & Live Harness | `done` | `AI-0047` | `e00856c11` | Ratchet `-CoreOnly -FullDocs` 9/9: `83` suites, `6,865` passed, `36` skipped, `0` failed. Hermetic: OpenAI+GLM `55`, Anthropic `40`, Gemini `47`, AI.Web `29`, AI unit `386`. Live 2026-11-28: Anthropic chat+stream pass, Gemini chat+embedding pass, GLM chat pass / embedding blocked, OpenAI blocked (no credit) | `hosted-and-generative-ai-providers` and `ai-prompt-and-http-projection` are `supported-extension`. `100` packages, `60` claims, `0` repair / `0` review |
| **T2.5** | Principal Review fixes for T1/T2 | `done` | — | `8befbef3a` | Ratchet `-CoreOnly -FullDocs` 9/9: `83` suites, `6,917` passed, `37` skipped, `0` failed. Cache topology `147`, AI unit `411`, AI.Web `29`, OpenAI+GLM `58`, Anthropic `53`, S3 hermetic `117`. Live 2026-11-29: Anthropic chat, stream and native structured output pass on `claude-sonnet-4-6`. Container: S3 on AWS Emulator `35` | Six findings resolved; see audit log |
| **T3** | Storage Overlays: Columns Layout, Read-Only Storage, Schema Investigation & Columns-Source Cutover | `T3a done; T3b pending` | `DATA-0183` | `f69bece5f` (`T3a`) | Ratchet `-CoreOnly -FullDocs` 9/9: `83` suites, `7,138` passed, `37` skipped, `0` failed. `Data.Core` `957`, `Relational` `262`, `Jobs.Sqlite` `141`, `Sqlite` `310`, `DuckDb` `73`, `Web.Extensions` `185`, `Web.OpenApi` `23`/`2` skipped, `Web.Admin` `29`, `Mcp.Verbs` `195`, `Mcp.Operations` `9`, `Cutover` `18`. `AotRelational` JIT smoke `OK` | `100` packages, `60` claims, `0` repair / `0` review. CoreOnly certified; Docker container lanes (`Postgres`, `Cockroach`, `MySql`, `SqlServer`, `Firebird`, `CrossProvider` cutover) and NativeAOT `aot-verify` not run here; `T3b` (declared encodings, codecs, row converter) pending |
| **T4** | Outcome-First, Agent-Assisted Discovery ("Needs, Not Packages") | `pending` | — | — | — | `outcomes.json` + `/_koan` Studio Capabilities Catalog + skills sync |
| **T5** | Reproducible Performance Benchmarks & 4-Replica Contention/Soak Suite | `pending` | — | — | — | `benchmarks/Koan.Benchmarks` + `Koan.Tests.MultiNodeContention` + published report |
| **T6** | Thin SPA Frontend Ergonomics (`watch()` Universal Store for React/Svelte/Vue + Vite) | `pending` | `WEB-0095` | — | — | `useSyncExternalStore` + Svelte `$store` compatible `watch()` in `/_koan/client.mjs` |
| **T7** | "60-Second Showstopper" Paradigm-Agnostic & Agent-Native Showcase | `pending` | — | — | — | Flat-SQL → Cutover → Document + Hybrid Search + MCP + Live Client golden spec |

---

## Per-Track Verification Checklist (Must Pass Before Committing Any Track)

Every Track commit MUST satisfy all 7 checks sequentially:

1. `dotnet build Koan.sln -p:NuGetAudit=false` → `0 Warning(s)`, `0 Error(s)`
2. Targeted new/modified test suites pass (`dotnet test <csproj> --no-build`)
3. `dotnet run --project tools/Koan.Packaging -- quality --output docs/reference/package-quality.json --markdown docs/reference/package-quality.md` → `0 repair, 0 review`
4. `dotnet run --project tools/Koan.Packaging -- product-surface --check` → exit `0`
5. `Get-ChildItem -Path samples -Recurse -Directory -Filter ".koan" -Force -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force`
6. `pwsh -NoProfile -File scripts/green-ratchet.ps1 -CoreOnly -FullDocs` → **9/9 legs PASS**
7. `pwsh -NoProfile -File scripts/skills-verify.ps1 -Structure` & `git diff --check` → exit `0`

---

## Audit Log (Appended by Track Coordinators)

- **2026-12-01 (T3a):** Verified and closed Track `T3a` (`DATA-0183`: `[Storage(Layout, ReadOnly)]` overlays, `Columns` layout binding/execution, `[FrameworkEntity]` shielding, `TEntity.Schema.Investigate`, HTTP/OpenAPI/client/MCP read-only outward projections, Studio/MCP schema surfaces, and Columns-source cutover).
  - **Verification:** `dotnet build Koan.sln -p:NuGetAudit=false` (`0` warnings, `0` errors); `Koan.Packaging quality` (`100` packages, `0` repair, `0` review); `Koan.Packaging product-surface --check` (`60` claims, `100` packages, current); `lint-capability-snippets.ps1 -Clean` (`8/8` compilable capability blocks, including `data/brownfield-columns.md#0`); `green-ratchet.ps1 -CoreOnly -FullDocs` (`9/9` legs PASS, `83` projects, `7,138` passed, `37` skipped, `0` failed); `skills-verify.ps1 -Structure` PASS; `AotRelational` JIT smoke against SQLite `OK`.
  - **Gatekeeper fixes during verification:**
    - `DuckDbEntityPlan.Hydrate(DbDataReader)`: DuckDB.NET's `GetValue` returns a `DateTimeKind.Unspecified` `DateTime` for `TIMESTAMPTZ` (failing `MappingValueConversion.To`), while `DuckDBParameter` binds `DateTime` and `DateTimeOffset` natively; `DuckDbEntityPlan.Hydrate` now reads `TimestampTz` columns via `reader.GetFieldValue<DateTimeOffset>(i)` without guessing a zone on naive `TIMESTAMP` columns (`DuckDbDialect.ForeignValues` stays `Default`).
    - `ReadOnlyStorageFilter`: evaluates `EntityAuthorization.Decide` before returning `405` so entity-level `[Access(...)]` / `IAuthorize` `401`/`403` takes precedence over `405` before body binding.
    - `RelationalColumnsMapping.Probe`: fallback binds `Object:$` with `ProbeRootObjectCodec` so `[FrameworkEntity]` types holding dictionaries/collections (e.g. `KoanOutboxEntry`) compile cleanly during `Schema.Investigate` / cutover `Plan()`.
    - Test, manifest, and doc alignment: fixed missing `using`s (`Koan.Data.Core.Sorting`, `Koan.Core`, `Koan.Data.Core`), `DefaultDataRouteSnapshot.Source` check in `ColumnsToDocumentCrossProviderSpec`, SQLite `t_ambig` distinct folded column names, `ManagedFieldRegistry` registration inside `KoanCompositionScope`, `Managed` source pairing for `EnsureReady`/`RemoveAll(Fast)` in SQLite Columns specs, `McpHarnessFixtureBase.ConfigureAppConfiguration` for `Koan:Mcp:Operations:Schema`, `product/claims.json` DuckDB `Specs/Columns/` paths, and `using Koan.Data.Core;` in `brownfield-columns.md`.
  - **What CoreOnly certifies (`07-test-plan.md`):** the relational spine; SQLite and DuckDb Columns end to end; `F11` and the projection guard (orchestrator); the read-only policy at the pipeline and its HTTP, OpenAPI, `client.mjs`, `Koan-Access` and MCP projections; framework-entity shielding; investigation via SQLite (on a `Managed`+`ReadWrite` source, without readiness) and the Core fallback; the pure, variant-aware policy resolution; Studio and MCP gating; SQLite(`Columns`) to SQLite(`Document`) cutover.
  - **What CoreOnly does not certify (`07-test-plan.md`):** Postgres, Cockroach, MySql, SqlServer and Firebird Columns (including ruling Q1's projected column name, which only MySQL and SQL Server build); cross-provider cutover; NativeAOT publish-and-run (`aot-verify`).
- **2026-11-28 (Principal Setup):** Initialized `koan-v2-1` Epic (`T1`–`T7`), ledger, and orchestrator starter prompts on top of certified Wave 20 baseline `b3454e3ec`.
- **2026-11-29 (T3 rulings):** `DATA-0183` accepted. Rulings Q1-Q8 and nine implementation traps folded into the ADR and the contract; an audit against the source found ten problems, all resolved. Where a ruling did not match the tree the contract follows the tree and says so (for example: `CompileProjections` did not call `ColumnNameOf`; `UpdateInPlace` does not exist yet, so its guard lives in the new `ReplaceCore`; shielding framework entities needed a new `[FrameworkEntity]` mark). The Epic README's T3 text and its ApiCompat statement were corrected to match.
- **2026-11-29 (T2.5):** Resolved the six Principal Review findings on T1/T2.
  - `BinaryCacheSerializer` awaits the stream copy before the buffer is read or disposed.
  - `AiTransientRetryHandler` no longer retries a `429` whose body (at most 8 KiB, buffered and re-presented intact with its headers) classifies as `Forbidden`, `Unauthenticated` or `InvalidRequest`; `credit_balance_exhausted`, observed live from OpenAI, joined the `Forbidden` codes. Proven over the loopback wire server (one journaled request for `insufficient_quota` and GLM `1113`).
  - S3: bucket creation is shared work no single caller can cancel, and a failed attempt is evicted before its failure is rethrown; the provenance probe carries the configured keys and trust root so the facts cannot disagree with adoption; the Moss presign body is written with `Utf8JsonWriter`.
  - `HealthProbeIntervalSeconds <= 0` disables the health monitor, as its documentation says; members stay Unknown and routable.
  - Anthropic structured output uses native `output_config.format` (`json_schema`); the synthetic tool and forced `tool_choice` are deleted. Verified live.
  - `POST /ai/sources/select` answers `404` for an unregistered source and keeps `409` for a registered source that is not ready.
  - **Deviation for review:** the `404` Problem word is the repository's existing canonical `absent`, not the `not-found` the review named, to avoid a second spelling for one meaning.
  - **Seen in passing, not changed:** `S3DiagnosticHandler` logs the upstream error body at Warning on a failed S3 response; Anthropic's `anthropic-version` default is `2023-06-01` while current documentation shows a newer one that rejects `temperature`/`top_p`; an `AiShape<T>` with dictionary-typed members is now refused up front for Anthropic because the native format requires closed objects; there is no typed failure kind for a model refusal.
- **2026-11-29 (T3 design, no code):** Mapped the relational spine, produced three independent designs, two adversarial reviews and one synthesized contract ([t3-design/](t3-design/README.md)). Owner review then widened the track into storage overlays: `[Storage(Layout, ReadOnly)]` on any adapter, `[Column]` precedence in both layouts, declared value encodings, an entity row converter in the first commit, read-only projected to HTTP, OpenAPI and MCP, deletion of the unused `[ReadOnly]` attribute, and no automatic layout election. Recorded as `DATA-0183` with status `proposed`, including eight questions open for the evaluator. Nothing is implemented and the contract's work packages must be re-cut.
- **2026-11-28 (T2):** Hosted AI providers and the HTTP projection graduated on hermetic wire-protocol suites; GLM added; live harness run once. Decisions and deviations for Principal Review:
  - **T2 needed production code, not only tests.** No retry, `Retry-After` handling, or failure shape existed. `Koan.AI` now owns one transient retry handler (`429`, `503`, `529` only; `Koan:Ai:Retry`) and one typed failure (`AiProviderException : HttpRequestException`, so existing catches keep working). `Koan.AI.Web` maps it to a redacted Problem (`502` for an upstream credential failure, `429`/`503` with `Retry-After`, `400`).
  - **Epic wording corrected against the tree:** routes are `/ai/embeddings` and `/ai/chat/stream` (not `/ai/embed`); structured output is `Ai.Chat<T>` (no `Ai.Prompt<T>`); source targeting is `ChatOptions.Source` / `Ai.Scope` / `Koan:Providers:Ai`; Gemini uses `batchEmbedContents` and `responseJsonSchema`; Anthropic has no embeddings; `tests/Suites/AI/Connectors/` is new.
  - **GLM is provider id `glm` inside `Sylin.Koan.AI.Connector.OpenAI`** (no new package), through an internal wire dialect. It declares `json_object` only (the vendor documents no `json_schema`; a requested schema travels as a system instruction), and drops embeddings on `api.z.ai`.
  - **Live cells are opt-in twice** (`KOAN_AI_LIVE=1` and a key), so the ratchet never spends money on a machine that holds keys. `scripts/set-ai-live-keys.ps1` stores keys by masked prompt into the ignored `local/.env.ai`.
  - **Live findings (dated receipt, 2026-11-28):** Anthropic's default model `claude-sonnet-4-5` retires 2026-11-30, so the default moved to `claude-sonnet-4-6`; GLM embeddings have no live receipt (the account's catalog lists no embedding model, `1211`); OpenAI could not be verified live (account without credit). An account-side refusal is reported as `blocked`, neither pass nor failure. A recording run wrote 22 sanitized fixtures; a scan for the exact key values found none. Recorded fixtures are git-ignored pending review.
  - **Open for review:** streamed tool-call deltas are not surfaced by any hosted adapter (the tool loop is proven non-streaming); the SSE projection has no terminal or error frame, so a truncated stream is only visible as a broken transport; a `429` whose vendor code means exhausted balance is still retried up to `MaxAttempts` before failing; newer Anthropic models reject the forced `tool_choice` Koan's structured output uses; `POST /ai/sources/select` answers `409` for an unregistered source where `404` may be intended; `AiOptions.HealthProbeIntervalSeconds = 0` does not disable monitoring as its XML doc says; the GLM connector docs say the vendor documents no model-listing route, while `GET /models` answered `200` on both endpoints during key validation; GLM vendor codes (`1113`, `1302`, `1305`, `1316`, `1317`) were added to the shared classifier on the vendor's documentation, and only `1211` was observed live.
- **2026-11-28 (T1):** `Sylin.Koan.Storage.Connector.S3` graduated and `Sylin.Koan.Data.Connector.DynamoDb` seeded. Decisions and deviations for Principal Review:
  - **The Epic's "official AWS Emulator container image" does not exist.** AWS's user guide states no prebuilt image is published; `AwsEmulatorFixture` builds one from AWS's documented Dockerfile (first run downloads the AWS package). The emulator is HTTPS-only with a per-run certificate and per-run SigV4 keys, and S3 is path-style only.
  - **`docs/recipes/entity-files.md` does not exist.** The page is `docs/capabilities/state/entity-files.md`; that page, `docs/recipes/accept-and-serve-files.md`, `capability-map.md` and `docs/reference/storage/index.md` were corrected instead.
  - **Three pre-existing defects found and fixed by the new suites** (recorded in `STOR-0013`): the SDK's ranged read fails on AWS's `206` to a ranged `HEAD` (caught only by the emulator lane; the first hermetic oracle had been tuned to the client and passed); `BlobRef.Store(bytes)`, `MediaRef.Upload(bytes)` and `IStorageService.Create(key, bytes)` disposed their stream before a remote provider read it; directory-marker keys were listed as objects.
  - **Presign moved in-provider** (local SigV4; Moss stays as an optional branch). `AutoCreateBuckets` is off by default; `Delete` stats first so it can report absence.
  - **Shared AWS primitives are linked internal source** (`src/Connectors/Shared/Aws/`), not a new package.
  - **Two S3 test projects, not one with a trait:** the ratchet's Docker-free lane filters by project name, so `*.AwsEmulator.Tests` and `*DynamoDb*` joined the container pattern; DynamoDb's Docker-free specs live in `Koan.Data.Connector.Dynamo.Hermetic.Tests`.
  - **`public-docs-lint` rule narrowed:** the numbered-sample pattern false-matched the namespace segment in `Connector.S3.Tests`; a leading dot now excludes it.
  - **Open for review:** DynamoDb answers every query with a full `Scan` plus framework-side filtering (declared as such) and serializes its document with `System.Text.Json`, following the CouchDb exemplar's code rather than its `TECHNICAL.md`; `IConditionalDeleteRepository` is not implemented. `S3StorageProvider.PresignViaMoss` still uses `PostAsJsonAsync`. `Koan.Cache/Serialization/BinaryCacheSerializer.cs` calls `CopyToAsync` without awaiting it (seen in passing, not touched). The emulator proves AWS's API model, not Amazon S3's durability, consistency, throttling or IAM behavior.
