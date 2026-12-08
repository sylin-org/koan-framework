---
type: GUIDE
domain: engineering
title: "Capability directory"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: reviewed
  scope: pillar-by-pillar inventory assembled from docs/reference/*/index.md, the capability map,
    and one external production consumer (gposingway/bundlingways-emporium.v2); expressions are
    verbatim from reference docs - this page owns no claims of its own
---

# Capability directory

What each pillar lets an application **do**, expressed at its smallest honest size, with the
packages involved, today's evidence, and the next shaping step. Three sibling documents carry
different cuts of the same truth and stay authoritative for it:

- [`product-surface.md`](../reference/product-surface.md) — generated package/maturity truth.
- [`capability-map.md`](../reference/capability-map.md) — outcome → exact package routing ("add AI").
- [`docs/capabilities/`](../capabilities/index.md) — the routed node tree agents fetch at runtime.

This page adds what none of them hold: the **verb-level surface** (pipelines, recipes, receipts,
hooks) in one place, an honest evidence column, and the shaping backlog derived from it.

**Evidence legend:** `verified` = protocol cold-run against published feed · `blind-run` =
exercised in the 2026-08-23 parallel evaluator sweep, node unmarked · `assessed` = documented,
not cold-run · `not assessed` = capability-map label · `shipped?` = source exists, no claim anywhere.

---

## Core — composition and environment

| Capability | Expression | Depth | Evidence |
|---|---|---|---|
| One-line composition | `builder.Services.AddKoan();` | compiles module constitution once; freezes composition | verified (every cold run) |
| Application declarations | `AddKoan(() => { Order.Lifecycle.BeforeUpsert(...); });` | rejected after freeze, correctively | assessed |
| Environment gating | `KoanEnv.Gate.Enforce(new KoanMagic(...))` · `.DevelopmentOnly` | consent flags; refusal names remedy | assessed |
| Explanation surfaces | `/health/live`, `/health/ready`, `/.well-known/Koan/facts`, `koan://facts`, `koan.lock.json`, `ai.elected.chat` / `.embed` / `.judge` facts | one facts envelope, many projections | verified |
| NativeAOT & compile-time shapes | `<PublishAot>true</PublishAot>` + `EntityDescriptor` member tables + `KOAN001`–`KOAN016` | `System.Text.Json` (`KoanJson`), zero-reflection entity shapes, compile-time guards (`ARCH-0149`) | verified (win-x64 web+console) |

## Data — persistence

| Capability | Expression | Depth | Evidence |
|---|---|---|---|
| Entity CRUD | `new Todo{...}.Save()` · `Todo.Get(id)` · `Todo.Query(x => ...)` · `todo.Remove()` | lifecycle hooks at boundary; provider-elected store | verified |
| Composable `EntityScope<T>` | `Todo.Where(...)` / `InPartition(...)` → `.First()`, `.Count`, `.Sort()`, `.Page()`, `.Stream()`, `.Include()`, `.Search()`, `.Remove()` | zero-allocation scope; bounded semantic removal across `string`, `Guid`, `int`, `long` keys (`DATA-0174`) | assessed |
| Progressive search | `[Searchable]` + `Entity.Search(...)` / `Entity.Where(...).Search(...)` | 3-tier `hybrid` / `native-fts` / `portable-filter` (`koan.data.search.mode`); never blocks writes (`DATA-0175`) | assessed |
| Hygiene, `[Unique]`, & unified validation | `[Trim]`/`[Lowercase]`/`[Uppercase]`, `[IgnoreStorage]`, `[Unique]`, `ValidationAttribute` + `Lifecycle.Rule(...)` | in-place pre-validation stamps (L2 cache-safe); `[Unique]` → `409 Conflict` (`unique-value`); multi-field `Reason.Invalid` (`DATA-0173`) | assessed |
| Atomic scopes, commands, & `Mutate` | `EntityContext.Atomic(...)` · `IPortableCommand<T>` / `SendPortable()` · `Entity.Mutate(id, m => ...)` | `Hold` or coordinated `Transaction` fallback; CAS retry loop; `[SoftDelete]` `DeleteIf` + `[Version]` batch hardening (`DATA-0177`) | assessed |
| Mutate-or-create, exact import, nested partitions | `Todo.MutateOrInsert(id, id => new Todo { ... }, m => m.Inc(t => t.Count))` · `Todo.Import(items)` · `using (EntityContext.SubPartition("hot"))` | conflict-aware insert plus `[Version]` CAS retry; `Import` keeps stamped state, timestamps and `[Version]` tokens; `""` targets the base partition; `Move` is version-fenced (`DATA-0185`) | assessed |
| Declarative state machines | `Lifecycle.States(e => e.Status, s => ...)` · `entity.Transition(verb, ...)` · `.Emits` / `.EmitsOnRemove` | `.Initial()`, guards, `access:`, `stamp:`, commit-safe bridges (`DATA-0178`) | assessed |
| Paging / streaming | `Todo.FirstPage(size)` · `Todo.Page(n,size)` · `Todo.AllStream()` · `Keyset<T>` | streams only where provider advertises bounded paging | verified |
| Batch upsert | `Todo.UpsertMany(items)` | atomicity = provider capability; `[Version]` CAS enforced across batches | assessed |
| Disjunctive facet counts | `Todo.FacetCounts(baseFilter, dimensions, activeSelections)` with `FacetDimension<Todo>.Single` / `Many` / `ForField` | leave-one-out counts over in-memory bitsets; loads every matching row, no record bound (`DATA-0186`) | shipped? |
| Polymorphic entity sets | `class Media : Entity` + `class Anime : Media` | `__koan_type` hint; root-set filter/page with pushdown | assessed |
| Adapter/source pinning | `[DataAdapter("sqlite")]` · `Koan:Data:Sources:{name}` | unreferenced adapter fails naming choices | verified (correction leg) |
| Store cutover | `Data.Source("Mongo").PromoteToDefault()` → `Plan`/`Run` | cross-store copy w/ readback proof; never auto-rollback | not assessed |
| Relationships & universal TTL | `[Parent<T>(OnDelete = Restrict \| Cascade \| SetNull)]` · `[Ttl]` / `[ExpiresAfter]` | cross-`TKey` edges; selective `.Include()` / `?with=`; portable TTL across SQL/NoSQL/`InMemory` (`DATA-0176`) | assessed |
| Soft delete | `Sylin.Koan.Data.SoftDelete` opt-in | recycle-bin/restore/purge grammar | not assessed |
| Conformance testing | `EntityConformanceSpecs<Todo>` · `EntityConformanceSpecs<TEntity, TKey>` | trait batteries skip when provider lacks capability; `string`, `Guid`, `int`, `long` keys | assessed |

## Web — HTTP projection

| Capability | Expression | Depth | Evidence |
|---|---|---|---|
| Entity HTTP API | `[Route("api/todos")] class TodosController : EntityController<Todo>;` | governed endpoint set incl. `/query`, `/search`, `bulk`, PATCH, `POST {id}/{verb}` state transitions; single seam | verified |
| Auto-projected `[Command]` routes | `[Command("POST /api/orders/{OrderId}/refund")]` | binds route + body, maps `Outcome<T>` to `Problem`, `Idempotency-Key` replay protection (`DATA-0177`) | assessed |
| Filter/sort/page over HTTP | `?filter={"status":"Pending"}&page=&pageSize=` (+`size` alias) | filter tree pushed down where declared; malformed → 400 | verified |
| Count/navigation metadata | `X-Total-Count`, RFC `Link` headers | toggled by `[Pagination]` policy | verified |
| Relationship expansion | `?with=customer,orders` or `?with=all` | selective direct edges; cross-`TKey`; 422 fail-closed; 413 caps | assessed |
| Context contributors | `IWebContextContributor` (`context.Where<Photo>(...)`) | AND-composed predicates flow into Data reads and SSE deletes | assessed |
| Hook pipeline | `IModelHook` · `ICollectionHook` · `IRequestOptionsHook` · `IEmitHook` · `IEntityEnricher` · `IEntityTransformer<T,TShape>` | ordered, same-shape, content-negotiated | assessed |
| Terse CRUD & audit | `Sylin.Koan.Web.Extensions` (`[RestEntity]`, `EntityAuditController<T>`) | explicit realizations only; state transitions live on `Lifecycle.States(...)` + `EntityController<T>` | not assessed |
| OpenAPI 3.1 contracts | `Sylin.Koan.Web.OpenApi` → `/openapi/v1.json`, `/swagger` | truthful `EntityController<T>`, `[Writes]`, RFC 7396/6902 PATCH, `KeysetPage<T>`, `Lifecycle.States`, `[Command]`, `writeOnly`/`readOnly`, discriminators (`WEB-0093`) | assessed |
| Server-sent events | `Sse.Stream(values)` · `[StreamChanges]` | typed JSON/text/envelopes; prior-snapshot deletes under `EntityAccess<T>`; replay NOT implied | shipped? |
| Admin surface | `Koan.Web.Admin` | — | shipped? |
| OpenGraph cards | `Koan.Web.OpenGraph` | — | shipped? |
| Static HTTP helpers | `KoanConditionalGet.TryNotModified` · `KoanContentNegotiation.Markdown` · `KoanSyndication.ServeAtom` / `ServeJsonFeed` · `SocialCardSvg.ServeSvg` | called by an action, not composed by `AddKoan()`; weak-ETag 304, `.md` representation, Atom / JSONFeed, SVG card (`WEB-0097`) | shipped? |

## Trust & identity

| Capability | Expression | Depth | Evidence |
|---|---|---|---|
| Sign-in providers & Dev Personas | config under `Koan:Web:Auth:Providers` · `/auth/dev` | OIDC/OAuth2 config-only or connectors; zero-config `/auth/dev` in Development (`404` in Production); incomplete intent = fail-fast startup | verified (test connector path) |
| Access rules & cross-surface parity | `[Access(read:"authenticated", remove:"is:admin")]` · `EntityAccess<T>` | projected identically across REST, MCP (incl. domain verbs), Analytics, pre-TopK Vector search, SSE deletes, and `[Writes]` (`SEC-0042`) | verified (HTTP leg) |
| Tenant isolation | `using (Tenant.Use(id)) { ... }` | ambient across data/cache/storage/context carriage; fails closed | blind-run (IDOR proven) |
| Field sensitivity & encryption | `[Privileged]` · `[Pii]`/`[Phi]`/`[Pci]` · `[Secret]` (`WirePolicy`) | `[Privileged]` stays SQL-indexable; `[Secret]` is `WriteOnly` everywhere; stripped from MCP, SSE, AI, Vector, Canon (`SEC-0041`) | assessed |
| Workload tokens | `Sylin.Koan.Security.Trust` | issue/verify machine tokens | not assessed |
| Durable person identity | `Sylin.Koan.Identity(.Web)` · MFA · passwords | survives provider changes | shipped? |

## Work — jobs and communication

| Capability | Expression | Depth | Evidence |
|---|---|---|---|
| Job-as-entity | `class SendDigest : Entity, IKoanJob<SendDigest>` | ledger is the queue; no worker infra | verified (restart survival) |
| Actions/chains/gates | `[JobAction]` · `[JobChain("a","b")]` · `[JobGate]`/`[JobPool]` · `[JobIdempotent]` · `[ParallelSafe]` | named actions, lanes, coalescing, concurrency control | assessed |
| Durable execution demand | `[JobPersistence(JobPersistenceMode.DataStore)]` | rejects at composition if unhonored | assessed |
| Submit without running work | `Koan:Jobs:Enabled=false` or `Koan:BackgroundServices:Enabled=false` | coordinator stays registered for submission; the worker and outbox sweeper (with the host-wide switch, every periodic worker) stay idle, and a read-only ledger no longer refuses boot (`JOBS-0012`) | assessed |
| Schedules + selection submit + bridges | `TEntity.Schedule.Every(...)` · `Lifecycle...Enqueue<TJob>(...)` · `SendDigest.Jobs.Trigger("daily")` · `digests.Where(...).Submit()` | cron/interval entity sweeps; commit-safe transition enqueue (`DATA-0178`); backpressured, receipt-bearing | assessed |
| Execution controls | `context.Progress(.5,"half")` · `context.Step(name, action)` · `context.Backoff(ts, key:)` | named step progress + AI trace forwarding; keyed backoff; one terminal decision | assessed |
| Deterministic job tests | `JobsTestDriver.From(host.Services)`, `KoanWebTestHost.Time` / `AdvanceTime` | production engine, no wall time | assessed |
| Entity events | `order.Events.Raise<OrderApproved>()` — lifts over selections and streams | settlement receipts (`WaitForSettlement`) | assessed |
| Transport distribution | `order.Transport.Send(ct)` · named channels (`channel:"priority"`) | snapshot semantics; RabbitMQ connector durable queues | assessed (RabbitMQ not assessed) |

## State & content — cache, storage, media

| Capability | Expression | Depth | Evidence |
|---|---|---|---|
| Cacheable reads | `[Cacheable]` on entity | profiles/provider election; Redis/Sqlite adapters; compatible with built-in `[Trim]`/`[Lowercase]` | shipped? (adapters present, node unrun) |
| Owned attachments & entity-owned files | `BlobRef.Store(...)` · `MediaRef.Upload(...)` · `[StorageBinding("main")] class Document : StorageEntity` | owned properties on any `Entity`; post-commit `StorageBlobGcContributor` & `MediaDerivationGcContributor`; `TryPresignRead` fallback (`STOR-0012`) | assessed |
| Storage election | profiles + `Provider`/`Mode`/priority | compile-once plan; replicated = Local+Remote; facts project each store's capability interfaces | assessed |
| Media entity ingest | `Photo.Upload(stream,...)` · `Photo.Store(bytes,...)` | SHA-256 dedup; tenancy/access inherited | verified (upload→derivative) |
| **Media recipe pipelines** | `MediaRecipe.New().AutoOrient().Resize(320).Name("s").Primary().EncodeAs("jpeg",q).Build()` under `[MediaRecipe("card")]` | staged grammar (orient→frame→rotate→shape→size→overlay→metadata→encode); startup validation; versioned fingerprints rotate derivatives; **config replaces code on name collision**; `GET /media/recipes[/{name}?as=appsettings]` inspection | verified |
| Direct pipeline | `source.AsMedia().Apply(recipe).WriteTo(dest)` | lazy until terminal; `Probe`/`ToBytes`/`Materialize` | verified (dual terminals identical) |
| Multi-source serving + diagnostics | `GET /media/{id}/{seed}`, `/media/source/{source}/{id}/{seed}`, `/media/ref/{key}/{seed}` | accumulating `AddMediaSource<T>()`; ETag/cache headers; `X-Koan-Media-*` (`STOR-0012`) | verified |
| Derivative persistence | framework-owned `MediaDerivation` records | auto-GC on replace/remove via `MediaDerivationGcContributor` | assessed |

## Intelligence — AI and vectors

| Capability | Expression | Depth | Evidence |
|---|---|---|---|
| Chat/embed/stream facade | `await Ai.Chat("...")` · `Ai.Embed(text)` · `await foreach (var d in Ai.Stream(...))` | zero-config local/CLI election; `Ai.Sources.Select(...)`; `Koan:Providers:Ai`; call-scoped `Ai.Scope(chat: "ollama")` | blind-run |
| Declarative AI work | `Ai.Understand<T>` · `AiJudge` / `.Verify(against:)` · `AiImage<T>` / `AiSpeech<T>` · `AiAgent` + `[Tools<...>]` · `AiPlaybook<TIn, TOut>` · `[AiCache]` | compiled JSON Schema + repair retry; System-1 ONNX -> System-2 escalation; `.InSession(...)`; `Ai.Traced` / `StreamAiTrace` | demonstrated |
| Pipeline middleware & reasoning options | `services.AddAiMiddleware<T>()` (`IAiMiddleware`) · `new ChatOptions { Effort = AiReasoningEffort.High, ThinkingBudgetTokens = 2048 }` | first registered runs outermost around `Chat` / `Stream` / `Embed` only; effort and budget map per provider (`AI-0048`) | assessed |
| Verb-gated & Cloud/CLI providers | `openai`/`openai-cli` (`codex`), `anthropic`/`anthropic-cli` (`claude`), `gemini`/`gemini-cli` (`gemini`/`agy`), `comfyui`, `onnx`, `ollama` | sandboxed `AiAttachment` (`Vision`/`PdfIn`); unsupported verb fails correctively; `onnx` also serves `Rerank` on CPU (`AI-0049`) | demonstrated |
| Runtime source control | `IAiSourceControl.Inspect(candidate)` → `Apply/Enable/Disable` | inspect-before-apply; health reset semantics | assessed |
| AI HTTP & SSE projection | `Sylin.Koan.AI.Web` → `/ai/chat[/stream]`, `/ai/embeddings`, `/ai/sources[/select]`, `StreamAiTrace` | no auth/quotas added by design | not assessed |
| Vector spaces on sources | `koan.Data.Source("Semantic").Vector<Media>(s => s.Dimensions(1536).Metric(Cosine))` | immutable plans; `Top/Where/AtLeast/Text/SemanticWeight`; execution diagnostics | blind-run (search); clauses per-adapter |
| Vector stores | SqliteVec · Qdrant · Weaviate ✅ · PgVector/Redis/Atlas/Mongo ⚠️ | no silent fallback ever | partial |
| Entity embeddings | `[Embed]` / `[Embedding]` + `Entity.Ai` via `Sylin.Koan.Data.AI` | save-time indexing; provider-derived dimensions | blind-run |
| Deferred AI / backup prototypes | see [deferred capabilities](deferred-capabilities.md) | retired from `HEAD` pending greenfield foundation | deferred |

## Agent surfaces — MCP

| Capability | Expression | Depth | Evidence |
|---|---|---|---|
| Entity & AI-work MCP projection | `[Mcp("...")]` on `Entity` (`class Todo : Entity`), `[Searchable]`, `Lifecycle.States`, domain-verb methods, and `AiPlaybook`/`AiAgent` | advertisement=enforcement; `{entity}_search`, `{entity}_{verb}`, `[Privileged]`/`[Secret]` redaction; `EntityAccess<T>` parity (`SEC-0041`, `SEC-0042`) | blind-run |
| Business tools + hints | `[Command]` · `[Tool]` (Koan.Web, ARCH-0141) · `[McpTool]` · `[McpReadOnly]`/`[McpDestructive]`/`[McpIdempotent]` · `[McpDescription]`/`[McpIgnore]` | hints, not enforcement; `[Command]` + `[Mcp]` projects idempotent tools (`DATA-0177`) | assessed |
| Self-description resources | `koan://self` · `koan://entities` · `koan://facts` | caller-scoped discovery | blind-run (facts) |
| Transports | STDIO default; Streamable HTTP deliberate | access/input/correlation preserved on failure | assessed |
| Explorer/operations consoles | `Koan.Mcp.Explorer` · `Koan.Mcp.Operations` | — | shipped? |

## Trusted records — canon

| Capability | Expression | Depth | Evidence |
|---|---|---|---|
| Canonized entity | `class Customer : CanonEntity` + `[MatchKey]` on Email | served at `/api/canon/customer`; `/api/canon/models` explains | not assessed |
| Pipeline phases | `ICanonPipelineContributor<T>` with `Phase => Validation` | phase→order→type ordering; park/fail semantics; 202/422 mapping | not assessed |
| Runtime control | `entity.Canonize()` · `ICanonRuntime.RebuildViews<T>()` | persistence/audit sinks replaceable independently | not assessed |

## Proof & operations — testing

| Capability | Expression | Depth | Evidence |
|---|---|---|---|
| Entity conformance suites | `EntityConformanceSpecs<Todo>` · `EntityConformanceSpecs<TEntity, TKey>` | skip ≠ certification; supports `string`, `Guid`, `int`, `long` keys (`TEST-0003`) | assessed |
| Web & container fixtures | `KoanWebTestHost.Start(...)` (`AsUser`, `Time` / `AdvanceTime`) · `Koan.Testing.Containers/Hosting` | in-memory `TestServer`, persona auth, `FakeTimeProvider` clock (`TEST-0003`) | assessed |
| Observability | `Koan.Observability` (OTel extracted, ARCH-0088) | — | shipped? |

## Unmapped families needing triage

`Koan.Classification(+Contracts)` · `Koan.ServiceMesh.Abstractions` ·
the messaging-core source family (no reference index, no map row) ·
`Koan.Identity.Credentials/Mfa/Passwords` ·
`Koan.Web.Backup` · `Koan.Orchestration.Cli.Core` — source ships, no reference index, no capability-map
row, no claim. Triage before anyone teaches them.

---

## Field harvest — production consumers

### gposingway/bundlingways-emporium.v2 (external consumer, pre-1.0 lineage; FFXIV catalog + CMS)

Patterns date to mid-2026 against older packages — treat as ergonomic evidence, not a supported
baseline; re-verify any pattern against the stable feed before teaching it.

Idiomatic highlights worth teaching: seven pinned hero-ladder recipes with version fingerprints;
recipe promotion from ad-hoc `?w=&h=` mutators; SPA consuming strictly named derivatives via typed
recipe unions; ingest-side fluent pipeline (`AsMedia(limits).ResizeFit.PreserveFormat.WriteTo`);
brand mascot recipe pinned to a stable slug id for LCP preload.

Friction signals → shaping candidates (ranked):

1. **Derivation lifecycle is app-owned** — write-through + orphan sweep hand-rolled (~7-file prewarm subsystem); blocked partly by missing `Storage.Create(string, Stream)` overload (obsolete byte[] API held alive with `#pragma CS0618`). → candidate capability: framework-owned warm/render API + sweep.
2. **Prewarm via HTTP self-call drained to force write-through**; the app's SSRF egress guard fought loopback until disabled (commit marked temporary). → in-process warm API deletes both problems.
3. **`Upload`/`Store` don't persist the entity row** — three call sites remember `.Upsert()`; one forgotten call = invisible blob. → ergonomics fix: persist-on-upload default or corrective warning fact.
4. **Non-idempotent keyed store writes** — `IOException "already exists"` handling rebuilt client-side. → get-or-create semantics.
5. **Unpinnable-slot story**: gallery/lightbox still emit raw `?w=&fit=&format=&q=` because prewarm can't cover free slots. → either documented pattern or first-class ad-hoc pinning.
6. **Windows-hostile keys**: Local sanitizer rejects `:` → app convention `__`. → document portable-key rule at provider level.
7. **Lineage setters `protected internal`** force duplicated stamp shims per entity subclass.
8. **SVG is a pipeline cliff** — sniff-and-bypass with custom validator/rasterizer. → safe-SVG story or explicit rejection correction.

Their engineering register (MEDIA-0004/0006/0007/0008) tracks several of these upstream already — cross-link rather than duplicate. Each candidate's current tree state and owner cross-links live in the [media & storage shaping register](media-shaping-register.md).

---

## Shaping plan

Ladder per pillar: **cold-run the floor → climb to the delight rungs → grow the nodes tree → fix code only where runs expose gaps.**

1. **AI (Leo priority)**: Phase 0 audit done via table above → Phase 1 cold-runs (`ai/semantic-search.md`, `embedding/portable.md`) → Phase 2 rungs: Orchestration RAG → Agents → Models → Review/Eval → then grow `docs/capabilities/ai/` leaves per ARCH-0134.
   - Shaping notes from the Models rung (2026-08-24): discovery hardening candidates — expose the Ollama health-probe timeout as a typed option (`Koan:Ai:Ollama:Discovery:HealthTimeoutMs`, today a 750ms literal in `OllamaAdapterContributor`); optionally re-probe a zero-source discovered set after boot instead of leaving it empty until restart. The corrective no-endpoint guard itself shipped with the rung.
2. **Media**: convert harvest frictions 3–8 into register entries/triage; decide ownership of prewarm/warm API (framework vs library guidance).
3. **Agents domain coverage**: `AI.Agents` rung doubles as the missing agents-domain validation; `records/canon.md` still needs its cold-run.
4. **Triage the unmapped families** before anyone teaches them; either give them reference indexes + map rows or mark them explicitly internal.
5. **Long tail**: remaining `not-yet-tested` nodes per domain, prioritized by route traffic.

Validation methodology for any row above: [evals/koan/capability-runs/PROTOCOL.md](../../evals/koan/capability-runs/PROTOCOL.md) - dev-source probe, feed proof, timed independent consumer.
