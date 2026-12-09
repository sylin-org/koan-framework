---
type: REFERENCE
domain: framework
title: "Koan Capability Map"
audience: [developers, architects, ai-agents]
status: current
last_updated: 2026-12-01
framework_version: v2.0.0
validation:
  date_last_tested: 2026-08-19
  status: verified
  scope: capability-to-package parity against the shipped inventory and claim ledger, and recipe link resolution
---

# Capability map

Translate an outcome into Koan pieces, name the exact package, then confirm behavior in the linked
recipe. This file carries what you need to *choose*; the links carry what you need to *build*.

It is the public index. Any coding agent can fetch it directly — no plugin, no local inspection — and
go from "I want to add search by meaning" to the exact package and its recipe in one hop. Fetch the
current revision rather than a pinned one: a frozen map hides every capability shipped since that tag.

## Outcome Quick-Router (Start Here)

State your need, not package IDs. Find the row that reads like what you want, open its recipes, and
start from the **Recommended Default Stack** — the first choice of every required ingredient across
those recipes, merged across the row. **Additional Supported Engines**
are the alternatives and optional add-ons the same recipes name: swap or add one when the application
needs it, and the Entity code stays the same. Each row is a starting point, not an install list — the
recipe says which ingredients a given step actually needs.

The same routing is machine-readable in [outcomes.json](outcomes.json), generated from the recipes by
`dotnet run --project tools/Koan.Packaging -- outcomes --output docs/reference/outcomes.json`, and a running application shows it in the
Development Studio (`GET /_koan`, `Sylin.Koan.Web.Admin`) under **Capabilities & Needs**: which modules
it composed, which recipes are already active, partial, or available, and the install lines and agent
prompt for the next step.

| Need | Recipes | Recommended Default Stack | Additional Supported Engines |
|---|---|---|---|
| **Store & Query Data** — I want to save my things, read them back, relate them to each other, and serve them quickly over HTTP. | [store-and-expose](../recipes/store-and-expose.md) · [model-things-that-relate](../recipes/model-things-that-relate.md) · [make-repeated-reads-fast](../recipes/make-repeated-reads-fast.md) · [expire-and-evolve-records](../recipes/expire-and-evolve-records.md) · [publish-to-a-named-channel](../recipes/publish-to-a-named-channel.md) · [poc-an-idea](../recipes/poc-an-idea.md) | `Sylin.Koan.App`, `Sylin.Koan.Cache`, `Sylin.Koan.Data.Connector.Sqlite`, `Sylin.Koan.Data.Core`, `Sylin.Koan.Web` | `Sylin.Koan.AI.Connector.Onnx`, `Sylin.Koan.Cache.Adapter.Redis`, `Sylin.Koan.Cache.Adapter.Sqlite`, `Sylin.Koan.Data.AI`, `Sylin.Koan.Data.Connector.Cockroach`, `Sylin.Koan.Data.Connector.CouchDb`, `Sylin.Koan.Data.Connector.Couchbase`, `Sylin.Koan.Data.Connector.Firebird`, `Sylin.Koan.Data.Connector.InMemory`, `Sylin.Koan.Data.Connector.Json`, `Sylin.Koan.Data.Connector.Mongo`, `Sylin.Koan.Data.Connector.MySql`, `Sylin.Koan.Data.Connector.Postgres`, `Sylin.Koan.Data.Connector.Redis`, `Sylin.Koan.Data.Connector.SqlServer`, `Sylin.Koan.Data.Cutover`, `Sylin.Koan.Data.SoftDelete`, `Sylin.Koan.Data.Vector.Connector.SqliteVec`, `Sylin.Koan.Testing.Hosting` |
| **Adopt or Cut Over Legacy Databases** — I already have databases and imperfect data, and I want to use them as they are or move them safely. | [adopt-and-migrate-legacy-databases](../recipes/adopt-and-migrate-legacy-databases.md) · [reconcile-messy-arrivals](../recipes/reconcile-messy-arrivals.md) | `Sylin.Koan.Canon`, `Sylin.Koan.Data.Connector.Sqlite`, `Sylin.Koan.Data.Core` | `Sylin.Koan.Canon.Web`, `Sylin.Koan.Data.Abstractions`, `Sylin.Koan.Data.Connector.Cockroach`, `Sylin.Koan.Data.Connector.DuckDb`, `Sylin.Koan.Data.Connector.Firebird`, `Sylin.Koan.Data.Connector.Mongo`, `Sylin.Koan.Data.Connector.MySql`, `Sylin.Koan.Data.Connector.Postgres`, `Sylin.Koan.Data.Connector.SqlServer`, `Sylin.Koan.Data.Cutover`, `Sylin.Koan.Jobs`, `Sylin.Koan.Mcp`, `Sylin.Koan.Mcp.Operations`, `Sylin.Koan.Web`, `Sylin.Koan.Web.OpenApi` |
| **Search by Keyword or Meaning** — I want people and agents to find records by the words they contain or by what they mean. | [search-by-keyword](../recipes/search-by-keyword.md) · [search-by-meaning](../recipes/search-by-meaning.md) | `Sylin.Koan.AI`, `Sylin.Koan.AI.Connector.Ollama`, `Sylin.Koan.Data.AI`, `Sylin.Koan.Data.Connector.Sqlite`, `Sylin.Koan.Data.Core`, `Sylin.Koan.Data.Vector`, `Sylin.Koan.Data.Vector.Connector.SqliteVec` | `Sylin.Koan.AI.Connector.Gemini`, `Sylin.Koan.AI.Connector.LMStudio`, `Sylin.Koan.AI.Connector.LlamaCpp`, `Sylin.Koan.AI.Connector.Onnx`, `Sylin.Koan.AI.Connector.OpenAI`, `Sylin.Koan.Data.Connector.InMemory`, `Sylin.Koan.Data.Connector.Json`, `Sylin.Koan.Data.Connector.Mongo`, `Sylin.Koan.Data.Connector.MySql`, `Sylin.Koan.Data.Connector.Postgres`, `Sylin.Koan.Data.Connector.SqlServer`, `Sylin.Koan.Data.Vector.Connector.Chroma`, `Sylin.Koan.Data.Vector.Connector.InMemory`, `Sylin.Koan.Data.Vector.Connector.Milvus`, `Sylin.Koan.Data.Vector.Connector.MongoAtlasVector`, `Sylin.Koan.Data.Vector.Connector.PgVector`, `Sylin.Koan.Data.Vector.Connector.Qdrant`, `Sylin.Koan.Data.Vector.Connector.RedisVector`, `Sylin.Koan.Data.Vector.Connector.Weaviate`, `Sylin.Koan.Mcp`, `Sylin.Koan.Web` |
| **Add Workflows, Jobs & Outbox** — I want records to move through states, slow work to finish reliably in the background, and other systems to hear when something happens. | [model-workflows-and-states](../recipes/model-workflows-and-states.md) · [run-work-in-background](../recipes/run-work-in-background.md) · [tell-another-system](../recipes/tell-another-system.md) | `Sylin.Koan.Communication`, `Sylin.Koan.Data.Core`, `Sylin.Koan.Jobs`, `Sylin.Koan.Web` | `Sylin.Koan.Communication.Connector.RabbitMq`, `Sylin.Koan.Jobs.Testing`, `Sylin.Koan.Mcp` |
| **Protect Identity, Tenants & Sensitive Fields** — I want people to sign in, see only what they are allowed to, stay separated by customer, and never leak sensitive fields. | [let-people-sign-in](../recipes/let-people-sign-in.md) · [control-who-can-do-what](../recipes/control-who-can-do-what.md) · [isolate-tenants](../recipes/isolate-tenants.md) · [protect-sensitive-fields](../recipes/protect-sensitive-fields.md) | `Sylin.Koan.Classification`, `Sylin.Koan.Data.Connector.Sqlite`, `Sylin.Koan.Data.Core`, `Sylin.Koan.Identity`, `Sylin.Koan.Identity.Tenancy`, `Sylin.Koan.Tenancy`, `Sylin.Koan.Web`, `Sylin.Koan.Web.Auth`, `Sylin.Koan.Web.Auth.Connector.Google` | `Sylin.Koan.Identity.Web`, `Sylin.Koan.Mcp`, `Sylin.Koan.Security.Trust`, `Sylin.Koan.Tenancy.Web`, `Sylin.Koan.Web.Auth.Connector.Atproto`, `Sylin.Koan.Web.Auth.Connector.Discord`, `Sylin.Koan.Web.Auth.Connector.Microsoft`, `Sylin.Koan.Web.Auth.Connector.Test`, `Sylin.Koan.Web.Auth.Server`, `Sylin.Koan.Web.Extensions`, `Sylin.Koan.Web.Sse` |
| **Add AI & Durable Agents** — I want AI to read, judge, and act on my data in steps that survive crashes, and outside agents to use my application safely. | [build-durable-ai-workflows](../recipes/build-durable-ai-workflows.md) · [read-an-image](../recipes/read-an-image.md) · [let-an-agent-use-my-app](../recipes/let-an-agent-use-my-app.md) | `Sylin.Koan.AI`, `Sylin.Koan.AI.Connector.Ollama`, `Sylin.Koan.AI.Connector.OpenAI`, `Sylin.Koan.Data.AI`, `Sylin.Koan.Mcp` | `Sylin.Koan.AI.Connector.Anthropic`, `Sylin.Koan.AI.Connector.Gemini`, `Sylin.Koan.AI.Connector.LMStudio`, `Sylin.Koan.AI.Connector.LlamaCpp`, `Sylin.Koan.AI.Connector.Onnx`, `Sylin.Koan.AI.Web`, `Sylin.Koan.Jobs`, `Sylin.Koan.Mcp.Explorer`, `Sylin.Koan.Mcp.Operations`, `Sylin.Koan.Testing`, `Sylin.Koan.Web.Auth` |
| **Store Files & Media** — I want people to upload files and photos, keep them with the records they belong to, and get them back in the sizes and formats I need. | [accept-and-serve-files](../recipes/accept-and-serve-files.md) · [photo-pipeline](../recipes/photo-pipeline.md) | `Sylin.Koan.AI`, `Sylin.Koan.AI.Connector.Ollama`, `Sylin.Koan.Data.AI`, `Sylin.Koan.Data.Connector.Sqlite`, `Sylin.Koan.Data.Vector`, `Sylin.Koan.Data.Vector.Connector.SqliteVec`, `Sylin.Koan.Jobs`, `Sylin.Koan.Media.Core`, `Sylin.Koan.Media.Web`, `Sylin.Koan.Storage`, `Sylin.Koan.Storage.Connector.Local` | `Sylin.Koan.Storage.Connector.S3`, `Sylin.Koan.Web.Sse` |
| **Expose APIs, Live Clients & Analytics** — I want typed API contracts, live browser frontends, a link I can share, and answers to questions about my own data. | [publish-api-contracts-and-clients](../recipes/publish-api-contracts-and-clients.md) · [connect-spa-frontends](../recipes/connect-spa-frontends.md) · [serve-a-web-frontend](../recipes/serve-a-web-frontend.md) · [share-a-prototype](../recipes/share-a-prototype.md) · [entity-analytics](../recipes/entity-analytics.md) | `Sylin.Koan.Data.Analytics`, `Sylin.Koan.Data.Analytics.Web`, `Sylin.Koan.Data.Connector.DuckDb`, `Sylin.Koan.Data.Connector.DuckDb.Native`, `Sylin.Koan.Data.Connector.Sqlite`, `Sylin.Koan.Web`, `Sylin.Koan.Web.Auth.Connector.Test` | `Sylin.Koan.Media.Web`, `Sylin.Koan.Storage`, `Sylin.Koan.Tenancy`, `Sylin.Koan.Web.Admin`, `Sylin.Koan.Web.Auth.Connector.Google`, `Sylin.Koan.Web.Auth.Connector.Microsoft`, `Sylin.Koan.Web.Forms`, `Sylin.Koan.Web.OpenApi`, `Sylin.Koan.Web.Sse` |
| **Operate, Observe & Ship** — I want to know the application works, harden it for real users, and ship it as one self-contained artifact. | [know-it-works](../recipes/know-it-works.md) · [harden-for-production](../recipes/harden-for-production.md) · [ship-a-single-binary](../recipes/ship-a-single-binary.md) | `Sylin.Koan.App`, `Sylin.Koan.Data.Connector.Postgres`, `Sylin.Koan.Data.Connector.Sqlite`, `Sylin.Koan.Data.Cutover`, `Sylin.Koan.Observability`, `Sylin.Koan.Testing`, `Sylin.Koan.Testing.Hosting` | `Sylin.Koan.AI.Connector.Onnx`, `Sylin.Koan.Classification`, `Sylin.Koan.Data.SoftDelete`, `Sylin.Koan.Data.Vector.Connector.SqliteVec`, `Sylin.Koan.Testing.Containers`, `Sylin.Koan.Web.Admin` |

Paradigms are not separate products. Flat SQL tables bound through the Columns layout (CoreOnly-proven
on SQLite and DuckDB), document stores, vector indexes, and AI or agent surfaces all sit under one
`Entity` grammar, so moving between them changes a package reference, configuration, and at most the
Entity's storage declaration (data moves through verified Cutover) rather than a rewrite.

## Start from what they actually said

This file is a lookup, and a lookup is the wrong first move for a vague ask. Route by the shape of the
request:

| They said | Start here |
|---|---|
| A vague outcome — *"I want to add AI"*, *"make it multi-tenant"* | the [recipe index](../recipes/index.md). Read it against the application in front of you and compose the answer: **Works if** says which recipes are a small step from here, **Costs** says what each would add to operate. |
| A named piece — *"add Mongo"*, *"use SqliteVec"* | the tables below |
| Only *"can this talk to X?"* | the [connector matrix](connector-matrix.md) — every provider Koan ships, on one screen, without reading this page |

Answering a vague ask with a package name skips the only part that mattered — which of five different
things they wanted, and whether the runtime they need exists at all.

## How to use this file

1. **Choose from the shelf below.** Package identifiers are exact — they are not derivable from a
   product name (`MongoDB` is `…Data.Connector.Mongo`, `PostgreSQL` is `…Data.Connector.Postgres`).
   Copy them; never construct them.
2. **A row is an outcome, not a package.** The relation runs both ways, so read the row, not the
   identifier:
   - **One outcome can need several packages.** Check *Also needs* before installing. Authentication
     needs a provider; media needs somewhere to put bytes; vector search needs an index. A `—` means
     the row stands on its own. Installing only the named package and stopping is the most common way
     to end up with a capability that composes but does nothing.
   - **One package can serve several outcomes,** so the same identifier appears in more than one row.
     That is not duplication — it is the same piece answering different business questions, and each
     row's recipe is the one that matters for that question.
3. **Open the linked recipe before writing code** against a piece you have not used in this
   application. It carries the install command, configuration keys, working code, and provider
   limits. If you cannot retrieve it, say so and use only what this file states.
4. **Prefer what the application already resolves.** Once a package is referenced, its own README is
   on disk beside the restored package and matches the version actually in use.

Every package identifier begins `Sylin.Koan.`. Namespaces remain `Koan.*`; the package and the
namespace deliberately differ.

The complete capability-to-package authority is
[product surface](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/product-surface.md).
Runnable end-to-end examples are in
[samples](https://github.com/sylin-org/koan-framework/blob/main/samples/README.md).

## Assessment

Most of this shelf carries a product claim: its behavior is assessed and evidenced. Only one piece ships
without one — it is installable and documented, but nothing has been promised about it.

| Package | Why it is listed |
|---|---|
| `Sylin.Koan.Data.Connector.DynamoDb` — **not assessed** | Amazon DynamoDB Entity store, new; its suite passes against the AWS Emulator, which grants no maturity, and queries run as a full Scan with framework-side filtering |

Recommend it only when the outcome needs it, and say plainly that it is not assessed. The complete
picture is in the
[product surface](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/product-surface.md).

A reference declares availability. It does not prove provider parity, external infrastructure, or a
particular operation. State an evidence gap plainly and offer the nearest honest seam.

## Start here

| Piece | Package |
|---|---|
| Scaffold a new application | `Sylin.Koan.Templates` |
| Web application bundle | `Sylin.Koan.App` |
| Foundation bundle (no Web) | `Sylin.Koan` |

[Quickstart](https://github.com/sylin-org/koan-framework/blob/main/docs/getting-started/quickstart.md)
· [Single-file app.cs](https://github.com/sylin-org/koan-framework/blob/main/samples/quickstart/README.md)
· [Adopt an existing app](https://github.com/sylin-org/koan-framework/blob/main/docs/getting-started/adopt-existing-app.md)

## Data

Pick exactly one Entity store unless the application genuinely owns more than one.

| Store | Package | Also needs | Recipe |
|---|---|---|---|
| JSON (file-backed) | `Sylin.Koan.Data.Connector.Json` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/Json/README.md) |
| InMemory | `Sylin.Koan.Data.Connector.InMemory` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/InMemory/README.md) |
| SQLite | `Sylin.Koan.Data.Connector.Sqlite` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/Sqlite/README.md) |
| DuckDB (embedded analytics) | `Sylin.Koan.Data.Connector.DuckDb` + `Sylin.Koan.Data.Connector.DuckDb.Native` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/DuckDb/README.md) |
| Declared analytics questions (named aggregations, materialized projections, agent asks) | `Sylin.Koan.Data.Analytics` + `Sylin.Koan.Data.Analytics.Web` | **one elected engine** — `Sylin.Koan.Data.Connector.DuckDb` (+ `.Native`) | [How-to](https://github.com/sylin-org/koan-framework/blob/main/docs/guides/data/entity-analytics.md) · [Recipe](https://github.com/sylin-org/koan-framework/blob/main/docs/recipes/entity-analytics.md) |
| MongoDB | `Sylin.Koan.Data.Connector.Mongo` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/Mongo/README.md) |
| PostgreSQL | `Sylin.Koan.Data.Connector.Postgres` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/Postgres/README.md) |
| MySQL or MariaDB | `Sylin.Koan.Data.Connector.MySql` | **a reachable MySQL 8.4 or MariaDB 11.8 LTS server** | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/MySql/README.md) |
| SQL Server | `Sylin.Koan.Data.Connector.SqlServer` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/SqlServer/README.md) |
| Redis | `Sylin.Koan.Data.Connector.Redis` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/Redis/README.md) |
| Couchbase | `Sylin.Koan.Data.Connector.Couchbase` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/Couchbase/README.md) |
| CockroachDB | `Sylin.Koan.Data.Connector.Cockroach` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/Cockroach/README.md) |
| CouchDB (document store) | `Sylin.Koan.Data.Connector.CouchDb` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/CouchDb/README.md) |
| Firebird | `Sylin.Koan.Data.Connector.Firebird` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/Firebird/README.md) |
| Amazon DynamoDB — **not assessed** | `Sylin.Koan.Data.Connector.DynamoDb` | an AWS account, or a running AWS Emulator in development | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/DynamoDb/README.md) |

Additive data behavior:

| Outcome | Package | Also needs | Recipe |
|---|---|---|---|
| Recoverable deletion (restore removed Entities) | `Sylin.Koan.Data.SoftDelete` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Data.SoftDelete/README.md) |
| Bind an existing SQL table (no Json column) with `[Storage(Layout = StorageLayout.Columns)]` and `[Column]`, enforce `[Storage(ReadOnly = true)]` across Data/HTTP/OpenAPI/MCP, and inspect bindings via `TEntity.Schema.Investigate()` | `Sylin.Koan.Data.Core` | **a relational adapter** (`Sylin.Koan.Data.Connector.Sqlite`, `DuckDb`, `Postgres`, `Cockroach`, `MySql`, `SqlServer`, or `Firebird`) | [adopt-and-migrate-legacy-databases](../recipes/adopt-and-migrate-legacy-databases.md) · [brownfield-columns](../capabilities/data/brownfield-columns.md) |
| Move the active default store, verifiably | `Sylin.Koan.Data.Cutover` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Data.Cutover/README.md) · [Guide](https://github.com/sylin-org/koan-framework/blob/main/docs/guides/data/default-route-cutover.md) |
| Continue a list from where its last page ended, in a declared order, counting nothing (`Keyset<T>`, `Entity.Page(order, after, size)`) | `Sylin.Koan.Data.Core` | `Sylin.Koan.Web` to seal the cursor and serve a declared collection | [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/data/index.md#the-application-vocabulary) |
| Compose filters, projections (`Select`), inline scalar aggregates (`Exists`, `Sum`, `Avg`, `Min`, `Max`), sorts, partitions, includes, paging, streaming, search, and bounded multi-key `Remove` (`EntityScope<T>`) | `Sylin.Koan.Data.Core` | — | [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/data/index.md#composable-entityscopet) |
| Enforce typed state machines (`Lifecycle.States`, `TEntity.States`), stateless `Lifecycle.Rule` checks, and transactional-outbox side-effect hooks (`KoanOutboxEntry`, `Koan:Data:Outbox`) | `Sylin.Koan.Data.Core` | optional `Sylin.Koan.Communication` (`.Emits` / `.EmitsOnRemove`) or `Sylin.Koan.Jobs` (`.Enqueue<TJob>`) | [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/data/entity-lifecycle.md#declarative-state-machines-lifecyclestates-and-rules-lifecyclerule) |
| Enforce referential delete behavior across keys (`[Parent<T>(OnDelete = ...)]`), universal row expiration (`[Ttl]` / `[ExpiresAfter]`), zero-ceremony `[RenamedFrom]` schema evolution (`TEntity.Schema.Backfill`), and `[Unique]` conflicts | `Sylin.Koan.Data.Core` | — | [expire-and-evolve-records](../recipes/expire-and-evolve-records.md) · [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/data/index.md#relationships-stay-in-the-model) |
| Coordinate atomic multi-entity commits (`EntityContext.Atomic`), multi-store commands (`IPortableCommand<T>` / `SendPortable`), and contended `Entity.Mutate` | `Sylin.Koan.Data.Core` | a provider with `DataCaps.Write.AtomicCommit` for `EntityContext.Atomic` | [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/data/index.md#hold-a-transaction-or-atomic-commit-across-a-scope) |
| Search over an Entity's declared text (`[Searchable]`, `Entity.Search`, `Entity.Where(...).Search`, `TEntity.SearchIndex.Status`/`Rebuild`) — progressive 3-tier `hybrid` / `native-fts` / `portable-filter` (`SearchQueryParser` + BM25 + 12-word `<mark>` snippets; writes never blocked) | `Sylin.Koan.Data.Core` | **optional** `Sylin.Koan.Data.AI` + vector store for `hybrid`, or SQLite (`FTS5`) / PostgreSQL (`tsvector`) / MySQL & MariaDB (`FULLTEXT`) / MongoDB (`` `$text` ``) for `native-fts`; portable fallback runs on all 14 adapters | [search-by-keyword](../recipes/search-by-keyword.md) · [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/data/index.md#search-declared-text) |

Do not hand-roll a deleted flag, a restore endpoint, or a copy script when the owning package exists.

[Entity recipe](https://github.com/sylin-org/koan-framework/blob/main/docs/guides/entity-capabilities-howto.md)
· [Data reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/data/index.md)

## Web

| Outcome | Package | Also needs | Recipe |
|---|---|---|---|
| HTTP conventions and 4-tier Entity controllers (`EntityReadController<T>`, `EntityWriteController<T>`, `EntityBulkController<T>`, `EntityController<T>`), `GET /search?q=...`, `POST /{id}/{verb}`, selective `?with=...`, `ETag`/`If-Match` via `[Version]`, every read answering `HEAD` | `Sylin.Koan.Web` | — | [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/web/index.md) |
| Project `ICommand<T>` / `IPortableCommand<T>` directly as HTTP endpoints (`[Command("POST /api/...")]` with `Idempotency-Key`, `StrictHold`, and `Outcome<T>` mapping) | `Sylin.Koan.Web` | optional `Sylin.Koan.Mcp` with `[Tool]`/`[Mcp]` to expose the same command as a tool | [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/web/index.md#project-commands-directly-command) |
| An entity write and what its hooks write commit as one, and a hook's refusal answers as a command's | `Sylin.Koan.Web` | a store that declares held transactions (SQLite) for the one commit | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Web/README.md#an-entity-write-commits-as-one) |
| Serve only the entity operations a controller overrides, each writing the members (`[Writes]`) and taking the input it declares, with its own hooks, each told the operation it serves | `Sylin.Koan.Web` | `Sylin.Koan.Mcp` for the overrides as tools | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Web/README.md#a-declared-entity-controller) |
| Write an entity from an HTML `<form>` (`_method` override, `303` Post/Redirect/Get, and `Problem.Sent` validation enrichment) | `Sylin.Koan.Web.Forms` | `Sylin.Koan.Web` and a `[Declared]` entity controller for form writes | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Web.Forms/README.md) |
| Run at one public URL, under a path, behind declared proxies | `Sylin.Koan.Web` | `Koan:Web:ApplicationUrl`, and `Koan:Web:TrustedProxies` behind a proxy | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Web/README.md#public-url-and-proxy) |
| Answer a request of the application in process, as its reader or as nobody | `Sylin.Koan.Web` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Web/README.md#a-request-answered-in-process) |
| Judge a route once before binding by your own declaration, and hand the action what the judgement found | `Sylin.Koan.Web` | an `IAuthorizationProvider` of yours | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Web/README.md#who-may-reach-a-route) |
| Keep sign-in cookies and protected sessions across a rebuilt container | `Sylin.Koan.Web` | `Koan:Web:KeyRingDirectory` on persistent storage | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Web/README.md#key-ring) |
| Shaping, hooks, and projection add-ons | `Sylin.Koan.Web.Extensions` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Web.Extensions/README.md) |
| Truthful OpenAPI 3.1 descriptions (`EntityOperationOpenApiTransformer` & `EntitySchemaTransformer`: `[Writes]`, Patch, `ETag`, transitions, `[Command]`, `WirePolicy`) | `Sylin.Koan.Web.OpenApi` | — | [publish-api-contracts-and-clients](../recipes/publish-api-contracts-and-clients.md) · [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Web.OpenApi/README.md) |
| Zero-build live typed browser client (`GET /_koan/client.mjs` & `/_koan/client.d.ts`: `createKoanClient`, `koan`, auto `ETag`/`If-Match`, `Idempotency-Key`, `Problem` errors, `live()` SSE sync; `Koan:Web:ExposeTypedClient`) and typed C# client (`KoanEntityClient<TEntity>` via `AddKoanEntityClient<TEntity>`) | `Sylin.Koan.Web` | — | [publish-api-contracts-and-clients](../recipes/publish-api-contracts-and-clients.md) · [Guide](https://github.com/sylin-org/koan-framework/blob/main/docs/guides/openapi-and-clients.md) |
| Live reactive Entity collections for React, Svelte, and Vue single-page frontends (`koan.<entities>.watch()`: `subscribe`/`getSnapshot` for `useSyncExternalStore`, Svelte `$store`, and Vue `shallowRef`; writable-only `mutateOptimistic` with rollback; Vite proxy + `/_koan/client.d.ts` types) | `Sylin.Koan.Web` | optional `Sylin.Koan.Web.Sse` with `[StreamChanges]` to keep stores live | [connect-spa-frontends](../recipes/connect-spa-frontends.md) · [WEB-0095](../decisions/WEB-0095-universal-reactive-watch-store-and-spa-client-ergonomics.md) |
| Server-sent events (`Sse.Stream`, `SseHub<T>`, `[StreamChanges]`) | `Sylin.Koan.Web.Sse` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Web.Sse/README.md) |
| Social/link preview cards | `Sylin.Koan.Web.OpenGraph` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Web.OpenGraph/README.md) |
| Unified Development Studio (`GET /_koan`; `StudioEnabled`, `StudioRoute`) and authenticated development diagnostics | `Sylin.Koan.Web.Admin` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Web.Admin/README.md) |

## Trust and isolation

| Outcome | Package | Also needs | Recipe |
|---|---|---|---|
| Authentication and authorization | `Sylin.Koan.Web.Auth` | **a provider** — a sign-in connector below, or a configuration-only OIDC/OAuth2 provider (no connector package needed) | [Auth recipe](https://github.com/sylin-org/koan-framework/blob/main/docs/guides/auth-howto.md) · [Authorization recipe](https://github.com/sylin-org/koan-framework/blob/main/docs/guides/authorization-howto.md) |
| Google sign-in | `Sylin.Koan.Web.Auth.Connector.Google` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Web/Auth/Google/README.md) |
| Microsoft sign-in | `Sylin.Koan.Web.Auth.Connector.Microsoft` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Web/Auth/Microsoft/README.md) |
| Discord sign-in | `Sylin.Koan.Web.Auth.Connector.Discord` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Web/Auth/Discord/README.md) |
| Deterministic sign-in for tests | `Sylin.Koan.Web.Auth.Connector.Test` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Web/Auth/Test/README.md) |
| AT Protocol sign-in | `Sylin.Koan.Web.Auth.Connector.Atproto` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Web/Auth/Atproto/README.md) |
| Issue tokens from this application | `Sylin.Koan.Web.Auth.Server` | — | [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/identity/index.md) |
| Durable person identity, with Koan's own id and the logins bound to it — bind by a same-site form POST to `/me/connections/{provider}/link`, never unbind the last | `Sylin.Koan.Identity` · `Sylin.Koan.Identity.Web` | a store with insert-only writes (SQLite, MongoDB, in-memory) | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Identity/README.md#a-person-and-their-logins) · [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/identity/index.md) |
| Inbound token trust | `Sylin.Koan.Security.Trust` | — | [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/identity/index.md) |
| Tenant isolation | `Sylin.Koan.Tenancy` | — | [Recipe](https://github.com/sylin-org/koan-framework/blob/main/docs/guides/tenancy-howto.md) · [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Tenancy/README.md) |
| Tenant operator console | `Sylin.Koan.Tenancy.Web` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Tenancy.Web/README.md) |
| Identity-bound tenancy | `Sylin.Koan.Identity.Tenancy` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Identity.Tenancy/README.md) |
| Field sensitivity, wire redaction, AI opt-in, and cross-surface `EntityAccess<T>` parity (`[Privileged]`, `WirePolicy`, `[AllowClassifiedAi]`, `KOAN006`/`KOAN012`/`KOAN013`) | `Sylin.Koan.Data.Core` | `Sylin.Koan.Classification` when fields also require AES-GCM encryption at rest | [Field classification & access](identity/field-classification-and-access.md) |
| Field-at-rest classification (`[Classified]`, `[Pii]`, `[Phi]`, `[Pci]`, `[Secret]`) | `Sylin.Koan.Classification` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Classification/README.md) · [Field classification & access](identity/field-classification-and-access.md) |
| Field hygiene (trim/casing on write via `[Trim]`, `[Lowercase]`, `[Uppercase]`) | `Sylin.Koan.Data.Core` | — | [Capability node](../capabilities/data/field-hygiene.md) |

## Work and integration

| Outcome | Package | Also needs | Recipe |
|---|---|---|---|
| Durable and scheduled work (`IKoanJob<T>`, `TEntity.Schedule.Every(...)`, `Lifecycle.Enqueue<TJob>`, crash-resumable `JobContext.Step(durable: true)` & `JobRecord.StepCheckpoints`) | `Sylin.Koan.Jobs` | — | [Recipe](https://github.com/sylin-org/koan-framework/blob/main/docs/guides/jobs-howto.md) · [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/jobs/index.md) |
| Deterministic Job tests | `Sylin.Koan.Jobs.Testing` | — | [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/jobs/index.md) |
| Entity events and snapshot transport (including commit-safe `Lifecycle.Emits` / `EmitsOnRemove`) | `Sylin.Koan.Communication` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Communication/README.md) · [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/communication/index.md) |
| RabbitMQ carriage | `Sylin.Koan.Communication.Connector.RabbitMq` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Communication/RabbitMq/README.md) |
| Redis broadcast carriage (best-effort) | `Sylin.Koan.Communication.Connector.Redis` | a Redis server | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Communication/Redis/README.md) |

## State and content

| Outcome | Package | Also needs | Recipe |
|---|---|---|---|
| Cache and derived state | `Sylin.Koan.Cache` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Cache/README.md) |
| Durable local cache | `Sylin.Koan.Cache.Adapter.Sqlite` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Cache.Adapter.Sqlite/README.md) |
| Shared Redis cache | `Sylin.Koan.Cache.Adapter.Redis` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Cache.Adapter.Redis/README.md) |
| Entity-owned files (`StorageEntity`, inline/collection `BlobRef` properties with `StorageBlobGcContributor` post-commit GC, and `IStorageService.TryPresignRead`) | `Sylin.Koan.Storage` · `Sylin.Koan.Storage.Connector.Local` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Storage/Local/README.md) · [Reference](storage/index.md) |
| Remote object storage on Amazon S3 or a local AWS Emulator (presigned URLs signed locally) | `Sylin.Koan.Storage.Connector.S3` | an S3 bucket and keys, or a running AWS Emulator in development | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Storage/S3/README.md) · [Reference](storage/index.md) |
| Media recipes, `MediaRef` (`SKCodec` probe + `.Url()` presign/route fallback), `MediaDerivationGcContributor` GC, and multi-source `AddMediaSource<T>()` (`/media/source/...`, `/media/ref/...`) | `Sylin.Koan.Media.Core` · `Sylin.Koan.Media.Web` | **a Storage connector** — Storage itself arrives with Media, but the bytes still need somewhere to live | [Recipe](https://github.com/sylin-org/koan-framework/blob/main/docs/guides/media-recipes-howto.md) · [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Media.Core/README.md) · [Reference](media/index.md) |

Prefer the local Storage path for a single node whose disk is backed up. Pick S3 when files must outlive one host, be shared across instances, or be fetched through time-limited presigned URLs; the same code runs against a local AWS Emulator in development, which is AWS's own implementation and not proof of Amazon S3 behavior.

## Intelligence

For "I want to add AI", start from the [recipe index](../recipes/index.md) rather than this table.
"Add AI" is several different projects with different runtimes and operating costs, and the index says
which ones this application is actually close to. Koan supports both local-first providers (Ollama,
LM Studio, ONNX, llama.cpp, ComfyUI) and hosted frontier providers (OpenAI, Anthropic, Gemini, and GLM through the OpenAI package).

| Outcome | Package | Also needs | Recipe |
|---|---|---|---|
| Model operations (`Ai` facade, `AiAgent`, `AiPlaybook` + `AiPlaybook.Step` + `RunDurable`, `AiJudge`, `AiImage`) | `Sylin.Koan.AI` | **one AI connector** from the rows below | [build-durable-ai-workflows](../recipes/build-durable-ai-workflows.md) · [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.AI/README.md) · [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/ai/index.md) |
| Ollama | `Sylin.Koan.AI.Connector.Ollama` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/AI/Ollama/README.md) |
| LM Studio | `Sylin.Koan.AI.Connector.LMStudio` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/AI/LMStudio/README.md) |
| ONNX (in-process embeddings, System-1 `Judge`, `Rerank`) | `Sylin.Koan.AI.Connector.Onnx` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/AI/Onnx/README.md) |
| llama.cpp (llama-server) | `Sylin.Koan.AI.Connector.LlamaCpp` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/AI/LlamaCpp/README.md) |
| OpenAI & Codex CLI (chat, streaming, embeddings, vision, PDF, tools, JSON schema, `Imagine`/`Edit`, transcribe, speak) | `Sylin.Koan.AI.Connector.OpenAI` | **an OpenAI API key** (`OPENAI_API_KEY` or `Koan:Ai:OpenAI:ApiKey`) **or** authenticated `codex` CLI outside Production | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/AI/OpenAI/README.md) |
| GLM — Zhipu AI / Z.ai (chat, streaming, tools, JSON mode, vision, embeddings on the mainland endpoint); provider id `glm`, shipped inside the OpenAI package | `Sylin.Koan.AI.Connector.OpenAI` (no separate package) | **a GLM API key** (`GLM_API_KEY`, `ZHIPU_API_KEY`, or `Koan:Ai:Glm:ApiKey`); route with `Koan:Providers:Ai=glm`, `ChatOptions.Source = "glm"`, or `Ai.Scope("glm")` | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/AI/OpenAI/README.md) · [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/ai/index.md#glm-zhipu-ai--zai) |
| Anthropic Claude & Claude CLI (chat, streaming, vision, PDF, tools, JSON schema) | `Sylin.Koan.AI.Connector.Anthropic` | **an Anthropic API key** (`ANTHROPIC_API_KEY` or `Koan:Ai:Anthropic:ApiKey`) **or** authenticated `claude` CLI outside Production | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/AI/Anthropic/README.md) |
| Google Gemini, Nano Banana & Gemini/Agy CLI (chat, streaming, embeddings, vision, audio, PDF, tools, JSON schema, `Imagine`/`Edit`) | `Sylin.Koan.AI.Connector.Gemini` | **a Gemini API key** (`GEMINI_API_KEY`, `GOOGLE_API_KEY`, or `Koan:Ai:Gemini:ApiKey`) **or** authenticated `gemini`/`agy` CLI outside Production | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/AI/Gemini/README.md) |
| ComfyUI (local workflow image generation & editing) | `Sylin.Koan.AI.Connector.ComfyUi` | **a reachable ComfyUI instance** (local port 8188 or configured endpoint) | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/AI/ComfyUi/README.md) |
| HTTP/SSE projection for AI operations & live traces | `Sylin.Koan.AI.Web` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.AI.Web/README.md) |
| `[Embed]` / `[Embedding]` on an Entity, `PlaybookRunRecord`, and `Entity.Ai` search/embed operations | `Sylin.Koan.Data.AI` | **an AI connector** to compute embeddings and **a vector connector** to store them | [build-durable-ai-workflows](../recipes/build-durable-ai-workflows.md) · [search-by-meaning](../recipes/search-by-meaning.md) · [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Data.AI/README.md) |
| Entity vector semantics | `Sylin.Koan.Data.Vector` | **one vector connector** from the rows below | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Data.Vector.Abstractions/README.md) · [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/ai/vector.md) |
| In-memory vector index | `Sylin.Koan.Data.Vector.Connector.InMemory` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/Vector/InMemory/README.md) |
| Durable local vector index | `Sylin.Koan.Data.Vector.Connector.SqliteVec` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/Vector/SqliteVec/README.md) |
| pgvector | `Sylin.Koan.Data.Vector.Connector.PgVector` | **Postgres with the `vector` extension** | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/Vector/PgVector/README.md) |
| Redis vectors | `Sylin.Koan.Data.Vector.Connector.RedisVector` | **a Redis deployment with Search/vector support**; plain Redis is insufficient | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/Vector/RedisVector/README.md) |
| Mongo Atlas vectors | `Sylin.Koan.Data.Vector.Connector.MongoAtlasVector` | **an Atlas deployment with Vector Search**; ordinary MongoDB is insufficient | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/Vector/MongoAtlasVector/README.md) |
| Qdrant | `Sylin.Koan.Data.Vector.Connector.Qdrant` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/Vector/Qdrant/README.md) |
| Weaviate | `Sylin.Koan.Data.Vector.Connector.Weaviate` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/Vector/Weaviate/README.md) |
| Milvus | `Sylin.Koan.Data.Vector.Connector.Milvus` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/Vector/Milvus/README.md) |
| Chroma | `Sylin.Koan.Data.Vector.Connector.Chroma` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/Vector/Chroma/README.md) |
| Elasticsearch vectors | `Sylin.Koan.Data.Vector.Connector.ElasticSearch` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/Vector/ElasticSearch/README.md) |
| OpenSearch vectors | `Sylin.Koan.Data.Vector.Connector.OpenSearch` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Data/Vector/OpenSearch/README.md) |

`[Embed]` (or `[Embedding]`) and the `Entity.Ai` gateway live in `Sylin.Koan.Data.AI`, and nothing else brings it in. Reference it
explicitly whenever an Entity save should produce a vector — the AI connector and the vector store do
not supply it on their own. Pin default or per-verb providers through `Koan:Providers:Ai` / `Koan:Providers:Ai.<Verb>`.

[AI and vector recipe](https://github.com/sylin-org/koan-framework/blob/main/docs/guides/ai-vector-howto.md)

## Agent surfaces

| Outcome | Package | Also needs | Recipe |
|---|---|---|---|
| MCP tools and resources over Entities, `{entity}_search`, `{entity}_{verb}` transitions, domain-verb methods, `[Command]` + `[Tool]`/`[Mcp]` tools, and `AiPlaybook`/`AiAgent` (with `EntityAccess<T>` and `[Privileged]`/`[Secret]` stripping) | `Sylin.Koan.Mcp` | — | [Agent-native recipe](https://github.com/sylin-org/koan-framework/blob/main/docs/guides/mcp-agent-native-howto.md) · [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Mcp/README.md) |
| Remote HTTP/SSE transport | `Sylin.Koan.Mcp` | — | [HTTP/SSE recipe](https://github.com/sylin-org/koan-framework/blob/main/docs/guides/mcp-http-sse-howto.md) |
| An agent reads any address of the application as itself, and every failure is one `Problem` | `Sylin.Koan.Mcp` | `Sylin.Koan.Web` | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Mcp/README.md#reading-by-address) |
| Human MCP console | `Sylin.Koan.Mcp.Explorer` | — | [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/agents/index.md) |
| Operational agent tools | `Sylin.Koan.Mcp.Operations` | — | [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/agents/index.md) |
| Agents ask declared analytics questions | `Sylin.Koan.Data.Analytics.Web` | `Sylin.Koan.Data.Analytics` + engine (`Sylin.Koan.Data.Connector.DuckDb`) | [Entity analytics how-to](https://github.com/sylin-org/koan-framework/blob/main/docs/guides/data/entity-analytics.md) |

## Trusted records

| Outcome | Package | Also needs | Recipe |
|---|---|---|---|
| Reconcile imperfect arrivals | `Sylin.Koan.Canon` | — | [Recipe](https://github.com/sylin-org/koan-framework/blob/main/docs/guides/canon-capabilities-howto.md) · [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/canon/index.md) |
| Review and commit over HTTP | `Sylin.Koan.Canon.Web` | — | [Reference](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/canon/index.md) |

## Proof and operations

| Outcome | Package | Also needs | Recipe |
|---|---|---|---|
| Application tests through a real host (`KoanTestHost.Start()`, `KoanIntegrationHost`, `KoanWebTestHost` with `FakeTimeProvider`/`.AsUser()`, and multi-key `EntityConformanceSpecs<TEntity, TKey>`) | `Sylin.Koan.Testing` · `Sylin.Koan.Testing.Hosting` | — | [Recipe](https://github.com/sylin-org/koan-framework/blob/main/docs/guides/testing-your-app.md) · [Reference](operations/index.md) |
| Real backing services in tests | `Sylin.Koan.Testing.Containers` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Testing.Containers/README.md) |
| OpenTelemetry export | `Sylin.Koan.Observability` | — | [README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Observability/README.md) |

Facts, health, and composition evidence need no package — they arrive with the foundation. See the
main skill for their addresses, and
[operations](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/operations/index.md).

## Choosing a data store

Keep Entity calls stable; choose the physical store from the business guarantee.

| Store | Best first fit | Boundary to settle |
|---|---|---|
| JSON | File-backed, zero-service state | Concurrency, process sharing, growth, and recovery |
| InMemory | Disposable tests and ephemeral work | No durability claim |
| SQLite | Durable local or single-node state | File ownership, concurrency, backup, and deployment shape |
| MongoDB | Document-oriented networked state | Query/consistency semantics, database naming, and existing data |
| PostgreSQL | General networked relational state | Schema ownership, transactions, connection policy, and operations |
| MySQL or MariaDB | Widely operated networked relational state | Schema ownership, transactions, connection policy, and operations |
| SQL Server | Microsoft relational environments | Schema ownership, transactions, connection policy, and operations |
| Redis | Keyed Entity state near a Redis topology | Query/stream limits, durability mode, and memory policy |
| Couchbase | Distributed document/key-value state | Bucket/query services, consistency, and operational topology |
| CockroachDB | Distributed SQL with PostgreSQL-shaped access | Supported SQL behavior, schema policy, latency, and topology |

Do not assume identical filters, paging, ordering, streaming, transactions, counts, or isolation
across stores. Inspect the selected one before promising an operation. Adding a store never moves
existing data — that is what the cutover package is for.

Keep search stores distinct from ordinary Entity persistence unless evidence proves both roles.

## AI and vector choices

Keep four choices separate even when one story uses all of them:

1. the named application operation;
2. the model provider route;
3. the embedding owner and provider;
4. the vector store and retrieval contract.

- Use the in-memory index only for bounded disposable work.
- Prefer SqliteVec when a durable local index matches the application's topology.
- Prefer PgVector when the application already operates Postgres and can enable its `vector` extension.
- Prefer RedisVector when the application already operates Redis with Search/vector support; plain Redis is
  not enough.
- Prefer MongoAtlasVector when the application already operates Atlas with Vector Search; ordinary MongoDB
  is not enough.
- Treat Qdrant, Weaviate, and Milvus as external dependencies with provider-specific filtering,
  paging, and operations.
- Treat Elasticsearch and OpenSearch as search-engine-backed paths; do not infer dedicated-vector
  behavior.
- Never imply that adding AI creates embeddings, acquires a model artifact, provisions an index, or
  migrates vectors.

## Boundaries that stay explicit

- Keep provider choice at composition and routing boundaries; keep ordinary Entity operations
  provider-neutral.
- Use explicit source, adapter, partition, and tenant scopes only where the outcome needs them.
- Apply the same authorization, tenant, and lifecycle rule across HTTP, MCP, Jobs, events, storage,
  media, AI, and vectors.
- Keep retry, timeout, cancellation, size, paging, and concurrency bounds visible.
- Do not treat a development identity, disposable store, hidden fallback, or optional provider as a
  production success path.
- Do not assume Koan provisions infrastructure, supplies backup or disaster recovery, or owns
  platform failover.
