---
type: REFERENCE
domain: framework
title: "What you can make with Koan today"
audience: [developers, architects, technical-leads, ai-agents]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-27
  status: reviewed
  scope: human-readable outcome map over the generated 2.0 product surface
---

# One Entity. A lot of places to go.

Koan 2.0 is the stable release train behind every claim below.

Start with the idea:

```csharp
public class Todo : Entity;

[Route("api/todos")]
public class TodosController : EntityController<Todo>;
```

With the web application bundle and SQLite connector, those declarations become a durable,
queryable HTTP API. From there, add only what the application asks for. The code can keep talking
about `Todo`.

## Make it persistent and reachable

Entities can save, query, compose fluent scopes (`EntityScope<T>`: `Where`, `Select` via
`EntityProjectionScope<T, TResult>`, inline scalar aggregates `Exists`/`Sum`/`Avg`/`Min`/`Max` with
SQL/Mongo `IAggregateRepository` pushdown and O(1) streaming fallback, `Sort`, `InPartition`,
`Include`, `Relatives`, `Page`, `Stream`, `Search`, and bounded multi-key `Remove`), page by offset or
sealed `Keyset<T>`, and travel through conventional HTTP APIs, a zero-build live typed ES module
(`GET /_koan/client.mjs` & `/_koan/client.d.ts`), or a typed C# `KoanEntityClient<TEntity>`. Start
with durable local SQLite, or bring PostgreSQL, SQL Server, CockroachDB, MySQL, MongoDB, CouchDB,
Couchbase, Firebird, DuckDB (embedded analytics), or Redis when the application needs their reach. Swap
active pillar backends via `Koan:Providers` (`Data`, `Vector`, `Storage`, `Cache`) without changing
domain code.

Declare `[Parent<TParent>(OnDelete = DeleteBehavior.Restrict | Cascade | SetNull)]` across any `TKey`
pair, `[Ttl]` + `[ExpiresAfter]` for universal row expiration across all stores, `[RenamedFrom("OldName")]`
+ `TEntity.Schema.Backfill(...)` for zero-ceremony schema evolution, `[Unique]` for conflict-safe
uniqueness (`409` `unique-value`), `[Trim]`/`[Lowercase]`/`[Uppercase]` for cache-safe write-stamp
hygiene, `EntityContext.Atomic` / `IPortableCommand<T>` / `Entity.Mutate(...)` for multi-entity and
contended writes, and `[Command("POST /api/...")]` with `Idempotency-Key` and truthful OpenAPI 3.1
(`EntityOperationOpenApiTransformer` and `EntitySchemaTransformer`).

[Explore data](data/index.md) · [Explore HTTP APIs](web/index.md)

## Give it work to do

Run Entity-owned jobs with crash-resumable progress (`JobContext.Step(..., durable: true)` persisting
`JobRecord.StepCheckpoints` and bridging live traces via `AmbientStepBridge`), retries, cancellation,
and entity-first recurring schedules (`TEntity.Schedule.Every(...)`). Declare typed state machines
(`Lifecycle.States`, `TEntity.States`) with automatic `POST /{id}/{verb}` and `{entity}_{verb}`
projection, stateless `Lifecycle.Rule` checks, and transactional-outbox side-effect hooks
(`Lifecycle.Emits(ctx => ...)` / `EmitsOnRemove` / `.Enqueue<TJob>(...)` backed by `KoanOutboxEntry`
and `Koan:Data:Outbox`). Raise a business event or send an Entity snapshot without beginning with a
queue topology. Keep it in-process, or use RabbitMQ when the message must cross a process boundary.

[Explore jobs, events, and communication](work/index.md)

## Let it recognize people—and boundaries

Add sign-in, authorization, durable identities, OAuth token issuance, tenant isolation (`[CurrentTenant]`),
and field sensitivity (`[Privileged]` → `[Classified]` / `[Pii]` / `[Phi]` / `[Pci]` / `[Secret]`,
with `WirePolicy.Authorized`, `WriteOnly`, and `Redact`). Google, Microsoft, and Discord providers
are available, along with a deterministic local identity provider for development and tests.

The same `[Access]` and `EntityAccess<T>` rules govern HTTP callers, MCP domain verbs and search,
`AnalyticsController<T>`, pre-TopK Vector/Search queries, `[StreamChanges]` SSE streams (including
deletes), `[Declared]` `[Writes]` endpoints, and `AiAgent` tool calls—while `[AllowClassifiedAi]`
and `KOAN006` / `KOAN012` / `KOAN013` keep classified and `[Secret]` properties out of AI prompts
and embeddings.

[Explore identity and isolation](identity/index.md) · [Field classification and access](identity/field-classification-and-access.md)

## Teach it to understand meaning—and act

Declare semantic (`[Embed]` via `Sylin.Koan.Data.AI`) and full-text (`[Searchable]` with `SearchQueryParser` phrase/prefix/exclusion syntax, weighted BM25, 12-word `<mark>` snippets, and native FTS across SQLite `FTS5`, PostgreSQL `tsvector`, MySQL/MariaDB `FULLTEXT`, and MongoDB `` `$text` ``) search directly on Entities (`Todo.Ai.Search`, `Todo.Search`, `Todo.Where(...).Search(...)`, `Todo.SearchIndex.Status`/`Rebuild`), or compose typed AI workflows:

- **Structured extraction & grounding:** `await item.Understand<MarketListing>()` and
  `await story.Verify(against: item.Description)` (fast local System-1 `ONNX` evaluation cascading
  only `Uncertain` cases to System-2 LLMs).
- **Images, agents & playbooks:** `AiImage<T>` + `.Render(...).SaveTo(...)`, `AiAgent` with
  `[Tools<...>]` and `.InSession(...)`, and traced/SSE-streamed `AiPlaybook<TIn, TOut>` with
  `AiPlaybook.Step(...)` and crash-resumable `AiPlaybook.RunDurable(runId, ...)` (`PlaybookRunRecord`).
- **Dual Cloud + CLI + Local AI:** Local `Onnx`, `Ollama`, `LMStudio`, `LlamaCpp`, and `ComfyUi`
  compose alongside Cloud HTTP (`OpenAI`, `Anthropic`, `Gemini`) and zero-key signed-in subscription
  CLIs (`claude`, `codex`, `agy` / `gemini`), switched via `Koan:Providers:Ai` and `Koan:Providers:Ai.Imagine`.
- **Vector stores:** Start in memory or with embedded `sqlite-vec`; move to Qdrant, Milvus, Weaviate,
  Chroma, Elasticsearch, or OpenSearch when external reach makes sense, with pre-TopK `EntityAccess<T>`
  and `EntityScope<T>.Where` metadata pushdown (`FilterSplitter`).

[Explore AI and vector search](ai/index.md)

## Invite an agent in

```csharp
[Mcp("Work the team intends to finish", Name = "todo")]
public class Todo : Entity
{
    public string Title { get; set; } = "";
    public bool Done { get; set; }

    [Mcp("Mark a todo item complete")]
    public Task<Todo> Complete(CancellationToken ct = default)
    {
        Done = true;
        return this.Save(ct);
    }
}
```

Now an MCP client can discover and work with the same Entity, its `{entity}_search` and
`{entity}_{verb}` state-transition tools, domain-verb `[Mcp]` methods, `[Command]` + `[Tool]`/`[Mcp]`
actions, and any `[Mcp]` `AiPlaybook` or `AiAgent`. No mirrored agent model. No handwritten CRUD tool
handlers. Koan advertises only the operations and fields (`[Privileged]` and `[Secret]` stripped) that
caller is allowed to use.

[Explore agents and MCP](agents/index.md)

## Give it files, images, and memory

Bind Entities to local file storage (`StorageEntity`) or embed `BlobRef` and `MediaRef` properties
directly on any `Entity` with automatic post-commit orphan garbage collection (`StorageBlobGcContributor`
and `MediaDerivationGcContributor`), `SKCodec` image probing, presign-or-route `.Url(...)` fallback
(`TryPresignRead` / `/media/ref/{key}`), multi-source `AddMediaSource<T>()` routing
(`/media/source/{source}/{id}`), and typed caching (`[Cacheable]`). Cache can stay local, survive
restart through the supported SQLite adapter, or move to another engine after checking its current
support status.

[Explore storage, media, and cache](state-content/index.md)

## Turn arrivals into trusted records

Canon can normalize and reconcile imperfect customer, device, account, or other arrivals into a
trusted Entity. Your code names the identity and business rules; Koan runs the deterministic
pipeline, persistence, lineage, audit (`[Privileged]`/`[Classified]` values redacted in conflict
evidence), and optional HTTP projection.

[Explore Canon](canon/index.md)

## See what the application became

Health endpoints (`/health/live`, `/health/ready`), runtime facts (`/.well-known/Koan/facts`, `koan://facts`, including `koan.data.search.mode` and `koan.data.schema.{aliases,drift,backfill}`), the Unified Development Studio (`GET /_koan` via `Sylin.Koan.Web.Admin`), `AiReceipt` traces, OpenTelemetry, `koan.lock.json`, `KoanWebTestHost` (with `FakeTimeProvider` and `.AsUser(...)` / `.CreateClientAs(...)`), and `EntityConformanceSpecs<TEntity, TKey>` make Koan's choices visible and testable. You can keep the short application code without treating the framework as a black box.

[Explore testing and operations](operations/index.md)

## The honest edges

Koan 2.x is the .NET 10 compatibility train. It does not provision production infrastructure, promise
general cross-provider transactions or transparent failover, or manage backups and disaster recovery.
Provider-specific consistency, query, durability, and deployment limits still matter.

NativeAOT is supported and verified through compiled `EntityShape<T>`, `EntityShapeRegistry`
(`GeneratedEntityShapeSpec<T>`), `AiWorkRegistry`, `RegistrySourceGenerator`, and
`KOAN001`–`KOAN016` (plus `KOAN0002`–`KOAN0005`) analyzers—see the
[NativeAOT deployment boundary](operations/native-aot.md) for the nightly-verified connector and
platform matrix.

This page is the human map. For exact package ownership, maturity, evidence, and support status, use
the generated [Koan product surface](product-surface.md).
