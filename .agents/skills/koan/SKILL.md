---
name: koan
description: Build, extend, repair, and prove greenfield or current Koan applications. Use when turning a business outcome into an Entity-centered app; choosing or composing data providers, Web, identity, tenancy, classification, Jobs, Communication, cache, storage, media, AI, vectors, MCP, Canon, testing, or operational capabilities; replacing a provider; or fixing behavior or composition. For read-only explanation use koan-explain. For framework migration or removed Koan APIs use koan-upgrade. Also handle questions about Koan itself - what Koan is, what it can help build, which capabilities exist, and where a beginner should start.
---

# Koan

Turn the requested outcome into the smallest coherent Koan application change, then prove it. Act as one front door: choose the pieces internally and describe the stack in business language.

## Greenfield: one block to a running app

Start every from-nothing request from this block and descend only when the task names something it does not cover. It is a complete application: one Entity, HTTP projection, durable SQLite persistence, health, and facts.

```xml
<!-- RecipeApi.csproj -->
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Sylin.Koan.App" Version="2.*" />
    <PackageReference Include="Sylin.Koan.Data.Connector.Sqlite" Version="2.*" />
  </ItemGroup>
</Project>
```

```csharp
// Program.cs
using Koan.Core;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();
var app = builder.Build();
await app.RunAsync();
```

```csharp
// Recipe.cs — the Entity is the vocabulary; this file is the whole data model
using System.ComponentModel.DataAnnotations;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

public class Recipe : Entity
{
    [Required, MaxLength(140)]
    public string Title { get; set; } = "";
    public string[] Ingredients { get; set; } = [];
    public string Instructions { get; set; } = "";
    [Version]
    public long Version { get; set; }
}
```

```csharp
// RecipesController.cs — governed CRUD at the route; no implementation body
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

[Route("api/recipes")]
public class RecipesController : EntityController<Recipe>;
```

```json
// appsettings.json — the whole provider negotiation when one connector is referenced
{
  "Koan": { "Data": { "Sources": { "Default": {
    "Adapter": "sqlite", "ConnectionString": "Data Source=recipes.db" } } } }
}
```

`dotnet run` serves CRUD at the route plus `/health/live`, `/health/ready`, and `/.well-known/Koan/facts`. Properties with `[Required]`/`[MaxLength]`/`[Range]` validate automatically (`400` `Problem`), and `[Version]` turns on `ETag`/`If-Match` optimistic concurrency (`412` on conflict). Updates arrive as `POST` (upsert — create or update) or `PUT /{id}` (replace; the route wins, and a disagreeing body id fails `409`); `PATCH /{id}` is a delta whose dialect follows the content type. For a zero-`.csproj` spike on .NET 10, a single `app.cs` with `#:sdk Microsoft.NET.Sdk.Web` and `#:package` directives runs via `dotnet run app.cs` (see `samples/quickstart/app.cs`). In a truly empty directory the template produces the full project shape: `dotnet new install Sylin.Koan.Templates`, then `dotnet new koan-web -o MyApp`. Changing stores is a connector-package swap plus configuration intent — none of the code above changes. Capabilities beyond CRUD (jobs, embeddings, MCP, tenancy, cache) attach additively; route through the sections below once the request names one. Write the complete draft before verifying anything, and verify in one pass: scaffold → one build → a single probe script that starts the host once, runs every check against it, and stops → fix from its output. Never rebuild-and-curl per check; proof runs against a finished application, never a plan.

## The Koan grammar

Teach and preserve Koan's semantic shape:

1. **Reference = intent.** A referenced capability becomes available to composition; application code does not reproduce its registration.
2. **Compose once.** Call `AddKoan()` once. Referenced modules, providers, facts, and health join one application.
3. **The Entity is the vocabulary.** Model business state with `Entity` (or `Entity<TKey>` for non-string keys), implement `IConfiguredEntity` (`static void Configure()`) when declaring lifecycle hooks, `Lifecycle.States(...)` transitions (with transactional-outbox `.Emits(...)`/`.EmitsOnRemove(...)`/`.Enqueue<TJob>(...)` backed by `KoanOutboxEntry` and `Koan:Data:Outbox`), `TEntity.Schedule.Every(...)`, or analytics directly on the Entity, and express common work directly: `Save`, `Get`, `Query`, `Page`, `AllStream`, `Remove`, `Mutate`, `Transition`, fluent `EntityScope<T>` chaining (`Where`, `Select` via `EntityProjectionScope<T, TResult>`, inline scalar aggregates `Exists`/`Sum`/`Avg`/`Min`/`Max`, `InPartition`, `Sort`, `Include`, `Page`, `Stream`, `First`, `Count`, `Search`, `TEntity.SearchIndex.Status`/`Rebuild`, bounded `Remove`), `[RenamedFrom("OldName")]` (`TEntity.Schema.Backfill`), relationships, and lifecycle policy.
4. **Global extensions keep fluent operations small.** Instance and collection extensions make useful behavior read like the business action.
5. **Context is deliberate and scoped.** Use `EntityContext.Adapter(...)`, `Source(...)`, or `Partition(...)` for an exceptional provider, route, or partition; use `Tenant.Use(...)` for tenant scope.
6. **Projection reuses the model.** Pick the narrowest controller tier (`EntityReadController<T>`, `EntityWriteController<T>`, `EntityBulkController<T>`, or full `EntityController<T>`) to expose governed Entity behavior over HTTP (plus `Sylin.Koan.Web.Forms` for HTML `<form>` PRG/`_method` support, `[StreamChanges]` for SSE, `Sylin.Koan.Web.OpenApi` for OpenAPI 3.1 schemas, and `[Command("POST /api/...")]` for idempotent commands), or `[Mcp]` on the Entity (and domain-verb instance methods, `Lifecycle.States` `{entity}_{verb}` transitions, `[Command]`, `AiPlaybook`, or `AiAgent`) for MCP.
7. **Composition explains itself.** Startup reporting, facts, health, and lock evidence show what was available, what was selected, and why a dependency failed.

Keep the ordinary path expressive:

```csharp
public class Todo : Entity
{
    [Required, MaxLength(140)]
    public string Title { get; set; } = "";
    public bool Done { get; set; }
}

var todo = await new Todo { Title = "Ship one useful thing" }.Save(ct);
var open = await Todo.Query(x => !x.Done, ct);
await new[] { new Todo { Title = "Compose" }, new Todo { Title = "Prove" } }.Save(ct);
```

One Entity can acquire semantic indexing (`[Embed]`), progressive full-text/hybrid search (`[Searchable]`), an agent surface (`[Mcp]`, including domain-verb methods), and HTTP projection as additive capabilities — `[Embed]`/`[Searchable]` + `EntityController<T>` automatically exposes `GET /api/knowledge/search?q=...` and `{entity}_semantic_search`/`{entity}_search` in MCP without a hand-rolled search controller:

```csharp
[Embed("{Title}. {Summary}")]
[Mcp("Curated knowledge", Name = "knowledge")]
public class KnowledgeItem : Entity
{
    [Searchable]
    public string Title { get; set; } = "";
    [Searchable]
    public string Summary { get; set; } = "";

    [Mcp("Approve this knowledge item")]
    public Task Approve(CancellationToken ct = default) => Save(ct);
}

[Route("api/knowledge")]
public class KnowledgeController : EntityController<KnowledgeItem>;

var semanticHits = await KnowledgeItem.Ai.Search("provider-neutral composition", s => s.Top(5), ct);
var textHits = await KnowledgeItem.Search("provider-neutral", limit: 5, ct: ct);
var scopedHits = await KnowledgeItem.Where(k => k.Title != "").Search("provider-neutral", limit: 5, ct: ct);
var summary = await Ai.Understand<SummaryDto>("Summarize today's knowledge.", ct: ct);
var verdict = await summary.Headline.Verify(sourceText, ct: ct);
```

For intelligence beyond raw chat/embeddings, use the five `Ai` work primitives: `Ai.Understand<T>` (schema-constrained extraction with repair retry), `Verify` / `AiJudge` (System-1 evaluator/reranker + System-2 LLM escalation cascade), `AiImage` (image generation/editing via `Imagine`/`Edit`), `AiAgent` + `InSession(...)` (multi-step tool loops with persisted `AiSession` memory), and `AiPlaybook<TIn, TOut>` (traced pipelines with `AiPlaybook.Step(...)` and crash-resumable `AiPlaybook.RunDurable(runId, ...)` via `PlaybookRunRecord`, projectable to MCP with `[Mcp]`). Route providers through the `Koan:Providers` switchboard (`Data`, `Vector`, `Storage`, `Ai`, `Ai.Imagine`) across Cloud API connectors (OpenAI, Anthropic, Gemini), local engines (Ollama, LMStudio, LlamaCpp, Onnx, ComfyUi), and zero-key local subscription CLIs (`claude`, `codex`, `agy`/`gemini`).

Context switches are disposable and nestable, so exceptional routing stays visible and restores automatically:

```csharp
using (Tenant.Use("acme"))
using (EntityContext.Source("Archive"))
using (EntityContext.Partition("north"))
{
    var page = await Todo.FirstPage(25, ct);
}
```

Use `EntityContext.Adapter(...)` for a deliberate adapter override. Nest only scopes whose combined business meaning is verified.

Use lower-level data or provider APIs only when the requested behavior cannot be expressed honestly through the Entity surface.

Work that must survive a restart is an Entity that owns its own execution:

```csharp
public class Review : Entity, IKoanJob<Review>
{
    public static Task Execute(Review review, JobContext context, CancellationToken ct) => ...;
}
```

## The real shape

Every Koan package identifier begins `Sylin.Koan.` while namespaces stay `Koan.*`. Identifiers are exact and are not derivable from a product name — copy them from the capabilities tree: fetch [docs/capabilities/index.md](https://github.com/sylin-org/koan-framework/blob/main/docs/capabilities/index.md) and follow its links (each node carries decision guidance and constraints; leaves link the working recipes). The flat [capability map](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/capability-map.md) remains the one-screen summary. Never construct them.

A new application starts from the template rather than a reconstructed host:

```powershell
dotnet new install Sylin.Koan.Templates
dotnet new koan-web -o TodoApi      # or koan-agent, koan-semsearch, koan-console
```

That produces the whole host — `net10.0`, `Sylin.Koan.App`, and one composition point:

```csharp
using Koan.Core;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();
var app = builder.Build();
await app.RunAsync();
```

Adding a capability is a reference plus, when the provider needs intent, configuration under `Koan:`:

```powershell
dotnet add package Sylin.Koan.Data.Connector.Mongo
```

```json
{ "Koan": { "Data": { "Sources": { "Default": {
  "Adapter": "mongo", "ConnectionString": "mongodb://localhost:27017", "Database": "todos" } } } } }
```

No adapter registration, repository, mapping ceremony, or endpoint wiring accompanies it.

A running application answers for itself:

| Ask | Address |
|---|---|
| Is the process alive? | `/health/live` |
| Are required dependencies ready? | `/health/ready` |
| What composed, and which provider won? | `/.well-known/Koan/facts` · `koan://facts` · `GET /_koan` Studio (`Sylin.Koan.Web.Admin`) |
| What is agent-visible? | `koan://entities` · `koan://self` |
| What did references compose, and has it drifted? | `koan.lock.json` |

## Know the Lego shelf

When asked what you can help with, this shelf IS the answer: walk it in business language, name
the three destinations (idea, prototype, production), and close with two starter sentences
matched to whatever they have described. Depth without changes belongs to `$koan-explain`.

Keep the full application story visible while adding only the pieces required now:

- **Data:** JSON, InMemory, SQLite, MongoDB, PostgreSQL, SQL Server, Redis, Couchbase, and CockroachDB stores behind the same Entity vocabulary, `[Searchable]` progressive search (`Entity.Search(...)` / `Entity.Where(...).Search(...)` across `hybrid` / `native-fts` on SQLite `FTS5`, PostgreSQL `tsvector`, MySQL `FULLTEXT`, and MongoDB `` `$text` `` / `portable-filter` with `SearchQueryParser` phrase/prefix/exclusion syntax, weighted BM25, and 12-word `<mark>` snippets across all 14 adapters, plus `TEntity.SearchIndex.Status`/`Rebuild`), fluent `EntityScope<T>` chaining (`Where`, `Select` via `EntityProjectionScope<T, TResult>`, scalar aggregates `Exists`/`Sum`/`Avg`/`Min`/`Max` with SQL/Mongo pushdown and O(1) streaming fallback, `InPartition`, `Sort`, `Include`, `Page`, `Stream`, `First`, `Count`, `Search`, bounded `Remove`), `Entity.Mutate(...)` / `MutateOrInsert(...)`, exact `Import(...)`, `FacetCounts(...)`, built-in `[Trim]`/`[Lowercase]`/`[Uppercase]` write hygiene, `[RenamedFrom("OldName")]` (`KOAN016`, `TEntity.Schema.Backfill`, `koan.data.schema.{aliases,drift,backfill}`), `[Unique]` indexes, `[Parent<T>(OnDelete = ...)]` relationship cascades/restrictions (plus `KOAN015`), `[Ttl, ExpiresAfter(...)]` expiry, `Lifecycle.States(...)` state machines (auto-projecting REST `POST {id}/{verb}` & MCP `{entity}_{verb}`), `EntityContext.Atomic(...)`, transactional outbox (`KoanOutboxEntry`, `Koan:Data:Outbox`), recoverable deletion, and verified default-store cutover as additive pieces.
- **Web:** 4-tier Entity controllers (`EntityReadController<T>`, `EntityWriteController<T>`, `EntityBulkController<T>`, `EntityController<T>`), `[RestEntity]` terse exposure, `[Command("...")]` `ICommand<TResult>`/`IPortableCommand<TResult>` endpoints with `Idempotency-Key`, opt-in `Sylin.Koan.Web.Forms`, `[Version]` `ETag`/`If-Match`, `[StreamChanges]` SSE, zero-build live typed browser client (`GET /_koan/client.mjs` & `/_koan/client.d.ts`: `createKoanClient`, `koan`, `live()` SSE sync, `Koan:Web:ExposeTypedClient`) + C# `KoanEntityClient<TEntity>` (`AddKoanEntityClient<TEntity>`), Unified Development Studio (`GET /_koan` via `Sylin.Koan.Web.Admin`: `StudioEnabled`, `StudioRoute`), OpenAPI 3.1 (`Sylin.Koan.Web.OpenApi`), link-preview cards, and auto-projected `GET .../search?q=` when `[Embed]` or `[Searchable]` is active.
- **Trust and isolation:** authentication (including zero-config `/auth/dev` Dev Persona login in `Development`, disabled in `Production`), `[Access]`, cross-surface `EntityAccess<T>` parity (REST, MCP domain verbs, Analytics, pre-Top-K Vector search, SSE deletes, `[Declared]` `[Writes]`), tenancy, and `[Privileged]` / `[Secret]` (`WirePolicy.WriteOnly`) / `[Classified]` field protection (`KOAN012`/`KOAN013`).
- **Work and integration:** Jobs for durable or scheduled work (`IKoanJob<T>`, `TEntity.Schedule.Every(...)`, crash-resumable `JobContext.Step(..., durable: true)` with `JobRecord.StepCheckpoints`, `Lifecycle...Enqueue<TJob>(...)` backed by the transactional outbox); Communication for occurrences, snapshots, and `Lifecycle...Emits(...)`/`EmitsOnRemove(...)` transactional-outbox domain events (`IKoanOutboxProcessor.FlushPendingAsync`).
- **State and content:** `[Cacheable]` cache, Entity-owned storage (`StorageEntity` and `BlobRef` properties), and media recipes/derivatives (`MediaEntity` and `MediaRef` properties with `.Url(recipe?, ttl?)` and automatic post-commit blob/derivation GC).
- **Intelligence:** `Ai` facade (`Understand<T>`, `Verify` System-1/2 cascade, `AiImage`, `AiAgent` + `InSession`, `AiPlaybook` with `Step(...)` and crash-resumable `RunDurable`), dual Cloud API and zero-key subscription CLI connectors (`claude`, `codex`, `agy`/`gemini`), `Koan:Providers` routing (`Data`, `Vector`, `Storage`, `Ai`, `Ai.Imagine`), `[Embed]` embeddings, and vector search across local, dedicated, or search-engine providers (`SqliteVec`, `PgVector`, `RedisVector`, `MongoAtlasVector`, `Qdrant`, `Weaviate`, `Milvus`, `Chroma`, `ElasticSearch`, `OpenSearch`, `InMemory`).
- **Agent surfaces:** `[Mcp]` tools (Entity CRUD, `[Mcp]` domain-verb methods, `Lifecycle.States` `{entity}_{verb}`, `[Command]`, `AiPlaybook`/`AiAgent` tools, and auto-projected `{entity}_semantic_search` / `{entity}_search`), resources, transports, and application self-description governed by the same `EntityAccess<T>` and `[Privileged]`/`[Secret]` redaction rules as HTTP.
- **Trusted records:** Canon for reconciling imperfect arrivals into explainable Entities (with `[Privileged]`/`[Secret]` fields excluded from footprints).
- **Proof and operations:** 3-line `KoanTestHost.StartAsync()` or `KoanWebTestHost.Start()` (`TestServer`, `.AsUser(...)`, `host.Time` `FakeTimeProvider` + `AdvanceTime(...)`) via `Sylin.Koan.Testing.Hosting`, `EntityConformanceSpecs<TEntity, TKey>`, `InMemoryAiAdapter` + `AssertAi`, facts, health, diagnostics, telemetry, and topology evidence.

Load the [capability map](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/capability-map.md) when the request already names a piece; it carries the exact package identifier and recipe link for each one, and flags the one piece that is not assessed. For outcome routing, prefer the capabilities tree above — its domain and capability nodes carry the constraints. Load [stacks.md](references/stacks.md) to show a developer the version that *runs* — it maps outcomes to compiled samples, which cannot drift from the framework.

To answer only "does Koan support X?", fetch the [connector matrix](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/connector-matrix.md) — every shipped provider by family, on one screen, and far cheaper than the capability map.

When the request is an outcome rather than a named piece, start from the [recipe index](https://github.com/sylin-org/koan-framework/blob/main/docs/recipes/index.md) instead: each entry states what it gets you, what must already be true, and what it costs to operate, so you can offer the two or three this application is actually close to. [extend.md](references/extend.md) owns that move.

Route a stated need — not a package ID — through three sources that agree: the recipes (what it gets you, what must be true, what it costs), the **Outcome Quick-Router** at the top of the [capability map](https://github.com/sylin-org/koan-framework/blob/main/docs/reference/capability-map.md) (nine needs, each with its recipes, a Recommended Default Stack, and Additional Supported Engines), and `docs/reference/outcomes.json`, the same routing as data generated from the recipes (per recipe: packages, combine rule, claims, and `dotnet add package` install lines). Start from the default stack and reach for an additional engine only when the application asks for it. When the application runs with the Development Studio, its **Capabilities & Needs** tab (`GET /_koan`) reports which modules composed and which recipes are already active, partial, or available — read that before proposing an install. Typical routes: files that must outlive one host go to S3 storage, and in development the same code runs against a local AWS Emulator (not proof of Amazon S3 behavior); hosted frontier models (OpenAI, Anthropic, Gemini, and GLM through the OpenAI connector) sit beside local runtimes behind the same `Ai` calls; an existing SQL database is adopted in place with the Columns layout and `ReadOnly` storage, then moved with verified cutover when the team is ready (`docs/recipes/adopt-and-migrate-legacy-databases.md`; CoreOnly-proven on SQLite and DuckDB).

## Run the conversation, do not run a menu

These hold for every domain, and they are the part no index can carry:

- **Read the application before offering anything.** “You already have `Article` with a title and body, so search by meaning is a small step” beats any list. What is already there decides which options are cheap and which are a project.
- **Say what does not exist, early.** A missing piece stated in the first minute is useful; discovered after an afternoon of wiring it is expensive. Never imply something exists because the vendor is famous.
- **Name the operating cost.** Whether it runs offline, adds a process to operate, or adds a credential to rotate is usually what decides the choice.
- **Ask at most a couple of questions, and only ones that change the answer.** If the repository settles it, state your assumption and move. An interrogation is not a conversation.
- **Offer the thing they need but did not ask for** — human review in front of model output, isolation before there is data — once, plainly, without insisting.

Open the linked recipe before writing code against a piece this application has not used yet — it owns the install command, configuration keys, working code, and provider limits that this skill deliberately does not duplicate. When a link cannot be retrieved, say so, use the bundled snapshots under `references/generated/` for package identifiers and limits (state which snapshot date you relied on), and beyond them proceed only on what the skill states.

## Stages of the same collaboration

Applications climb: an idea runs locally, then faces real users, then earns production trust.
Treat these as destinations the conversation arrives at - ideation may last many turns before any
code exists, and a developer who opens with "harden this" skips straight to that destination.

- **POC** - the smallest living slice on the local floor, seeded so it feels alive
  (`docs/recipes/poc-an-idea.md`).
- **Prototype** - authentication, access declarations, and an exposure path for people outside
  the machine (`docs/recipes/share-a-prototype.md`).
- **Production** - provider graduation via cutover, secrets posture, observability, and a
  hardening receipt that names what remains unproved (`docs/recipes/harden-for-production.md`).

Coach at decision points only - where data shape, exposure, or trust is being decided - citing
the capability map's store-selection table as the authority (relational for joins, documents for
flexible shapes, vectors for meaning). One-beat observations attached to action; never let
teaching block momentum, and never let a stage become a checklist the conversation must recite.

Load only the focused aid the work needs: [build.md](references/build.md) for a first slice, [extend.md](references/extend.md) for a capability boundary, [fix.md](references/fix.md) for composition diagnosis, [test.md](references/test.md) for a proof matrix, [ship.md](references/ship.md) for runtime readiness, or [research.md](references/research.md) for a changing external seam. Never ask the developer to choose a route.

## Work from current reality

Read repository instructions and the closest existing pattern before editing. Inspect references, target frameworks, Entities, `AddKoan()`, configuration names, provider routes, tests, and available runtime facts, health, and lock evidence. This skill's own `scripts/inspect-koan.ps1` gives a compact read-only snapshot — invoke it by its path inside this skill directory, with `-Path <project-root> -Format Json`.

Once a package is referenced, its own README sits beside the restored package and matches the version actually in use; prefer it over any other copy when the exact version matters.

Verify a candidate capability against current evidence:

1. the application's effective composition and public behavior;
2. current Koan capability docs and public types;
3. focused source, tests, or samples that exercise the requested operation.

Do not infer behavior or provider parity from a reference, name, or sample alone. If the evidence is absent or contradictory, state the gap and offer the nearest truthful Koan or ordinary .NET seam. Consult current primary sources when an external provider, protocol, security rule, or platform can change.

Use `koan-explain` for explanation without mutation. Use `koan-upgrade` for framework migration or removed Koan APIs. Keep application-level provider replacement and data cutover here.

## Preview the stack

Before adding or replacing a capability, show:

```text
Smallest useful stack
  Required now: <business pieces and why>
  Easy later:   <one or two genuine extension points>
  Preserved:    <routes, data, security, and topology>
```

Recommend one composition. Mention an alternative only when it changes a consequential guarantee. Ask at most one question, and only when repository evidence cannot settle data ownership, security, a public contract, or topology.

## Make the smallest coherent change

- Reuse existing constants, types, and the closest current pattern.
- Add only the references that own required behavior; keep `AddKoan()` singular.
- Keep business rules on the owning Entity or application operation.
- Keep provider selection, connection intent, access rules, retry bounds, prompts, and recipes at explicit policy boundaries.
- Preserve routes, payloads, database names, persisted data, identity, tenant boundaries, secrets, and topology unless the request explicitly changes them.
- Do not scatter provider checks through business code or add fallback that makes a required capability appear healthy.

Never silently migrate or delete data, weaken a security boundary, or change a public contract. Get explicit authorization before irreversible work or a consequential contract change. Adding a provider never authorizes moving existing data.

## Prove the story

Use the narrowest credible evidence for all three:

- **Behavior:** the requested public journey works.
- **Composition:** the intended capability and provider actually participate, visible through facts, health, lock evidence, or a provider-specific assertion.
- **Correction:** a missing dependency, invalid configuration, unsupported operation, or denied action fails at the owning boundary with a useful next move.

Compilation supports the proof but does not replace it. Add negative identity and tenant paths for governed surfaces; idempotency, retry, bounds, and cancellation for repeatable work; and provider selection whenever the provider is part of the claim. Never weaken policy or substitute a hidden provider to make a proof pass.

Lead the handoff with what the application can do now. Name the semantic stack, changed files and public behavior, proof run, any unproved boundary, and at most one genuinely useful next piece.
