# First useful slice

Use this reference when a new application or domain slice needs a concrete starting shape.

## Start with one sentence

Capture:

- **Intent:** what one user or operator can do.
- **Expression:** the Entity, operation, route, job, prompt, or resource that makes it visible.
- **Guarantee:** what survives, who may act, and what failure says.
- **Owner:** the application concept that owns the rule.

If the outcome contains several independent “and” clauses, choose the earliest useful vertical slice. Keep the rest as additive pieces.

## Shape the slice

1. Choose one `Entity` (or `Entity<TKey>` for non-string keys) or `ICommand<TResult>` / `IPortableCommand<TResult>` (`[Command("POST /api/...")]` with `Idempotency-Key` support) as the vocabulary. Implement `IConfiguredEntity` (`static void Configure()`) when declaring `Lifecycle.Rule`/`Lifecycle.States(...)` (`.Emits`/`.Enqueue` via the transactional outbox), `TEntity.Schedule.Every(...)`, or analytics directly on the Entity, and chain `EntityScope<T>` (`Where`, `Select` via `EntityProjectionScope<T, TResult>`, scalar aggregates `Exists`/`Sum`/`Avg`/`Min`/`Max`, `InPartition`, `Sort`, `Include`, `Page`, `Stream`, `First`, `Count`, `Search`, bounded `Remove`) or `Entity.Mutate(...)` for fluent queries, projections, and concurrency-safe updates.
2. Add only the attributes and controller tier the slice needs: `[Required]`/`[MaxLength]`/`[Range]` validation, built-in `[Trim]`/`[Lowercase]`/`[Uppercase]` hygiene, `[RenamedFrom("OldName")]` (`KOAN016`, `TEntity.Schema.Backfill`), `[Unique]` indexes, `[Parent<T>(OnDelete = ...)]` edges, `[Ttl, ExpiresAfter(...)]` expiry, `[Privileged]` / `[Secret]` (`WirePolicy.WriteOnly`) / `[Classified]` field protection, `[Version]` for `ETag`/`If-Match` concurrency, `[Cacheable]` for cached lookups, `[StreamChanges]` for SSE, `[Embed("...")]` and `[Searchable]` for auto-projected `GET .../search?q=` (`Entity.Search(...)`, `Entity.Where(...).Search(...)`, `TEntity.SearchIndex.Status`/`Rebuild`, and `{entity}_semantic_search`/`{entity}_search` in MCP), `[Mcp("...")]` on Entities, domain-verb instance methods, `[Command]` types, and `AiPlaybook`/`AiAgent` types, `BlobRef`/`MediaRef` owned asset properties (`.Url(recipe?, ttl?)` + automatic post-commit GC), and the right controller tier (`EntityReadController<T>`, `EntityWriteController<T>`, `EntityBulkController<T>`, or `EntityController<T>`, plus `GET /_koan/client.mjs` / `KoanEntityClient<TEntity>` for typed clients, `Sylin.Koan.Web.Admin` for `GET /_koan` Studio, `Sylin.Koan.Web.Forms` if serving HTML `<form>` posts, and `Sylin.Koan.Web.OpenApi` for OpenAPI 3.1 schemas).
3. Choose only the Data (`EntityContext.Atomic` for store-held or coordinated atomic work + `KoanOutboxEntry` transactional outbox), Web, identity (zero-config `/auth/dev` Dev Persona login works automatically in `Development` when `Sylin.Koan.Web.Auth` is referenced), Jobs (`TEntity.Schedule.Every`, crash-resumable `JobContext.Step(durable: true)`), AI (`Ai.Understand<T>`, `Verify`, `AiImage`, `AiAgent` + `InSession`, `AiPlaybook` + `Step` + `RunDurable`, Cloud + zero-key CLI connectors `claude`/`codex`/`agy`/`gemini`, and `Koan:Providers` routing), vector, storage, media, Communication (`Lifecycle...Emits` / `EmitsOnRemove`), MCP, or Canon pieces required by that journey.
4. Reference those capabilities and keep one `AddKoan()` composition (scaffold from `dotnet new koan-web`, `koan-agent`, `koan-semsearch`, or `koan-console`; for instant single-file spikes on .NET 10, `dotnet run app.cs` works without a `.csproj`).
5. Put real policy—authorization, routing, tenant isolation, retries, prompts, recipes—at its owning boundary.
6. Exercise the public journey, selected composition, and one useful corrective failure.

For an existing application, preserve routes, payloads, identity behavior, database names, data, and topology unless the request changes them. Adopt one aggregate or capability first; do not rename the application's language merely to resemble an example.

## A good first slice

A developer can narrate the stack in business language, every referenced piece participates, the chosen provider is visible, one public journey works, and a missing or denied dependency fails usefully.
