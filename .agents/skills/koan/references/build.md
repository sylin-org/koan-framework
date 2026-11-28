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

1. Choose one `Entity` (or `Entity<TKey>` for non-string keys) or `ICommand<TResult>` (`[Command("...")]`) as the vocabulary. Implement `IConfiguredEntity` (`static void Configure()`) when declaring `Lifecycle.Rule`/`Lifecycle.States(...)`, `Entity.Schedule.Every(...)`, or analytics directly on the Entity.
2. Add only the attributes and controller tier the slice needs: `[Required]`/`[MaxLength]`/`[Range]` validation, built-in `[Trim]`/`[Lowercase]`/`[Uppercase]` hygiene, `[Unique]` indexes, `[Parent<T>(OnDelete = ...)]` edges, `[Ttl, ExpiresAfter(...)]` expiry, `[Privileged]` / `[Secret]` (`WirePolicy.WriteOnly`) field protection, `[Version]` for `ETag`/`If-Match` concurrency, `[Cacheable]` for cached lookups, `[StreamChanges]` for SSE, `[Embed("...")]` and `[Searchable]` for auto-projected `GET .../search?q=` (`Entity.Search(...)`, `Entity.Where(...).Search(...)`, and `{entity}_semantic_search`/`{entity}_search` in MCP), `[Mcp("...")]` on Entities, domain-verb instance methods, and `AiPlaybook`/`AiAgent` types, `BlobRef`/`MediaRef` owned asset properties, and the right controller tier (`EntityReadController<T>`, `EntityWriteController<T>`, `EntityBulkController<T>`, or `EntityController<T>`, plus `Sylin.Koan.Web.Forms` if serving HTML `<form>` posts).
3. Choose only the Data (`EntityContext.Atomic` for store-held or coordinated atomic work), Web, identity (zero-config `/auth/dev` Dev Persona login works automatically in `Development` when `Sylin.Koan.Web.Auth` is referenced), Jobs (`Entity.Schedule.Every`), AI (`Ai.Understand<T>`, `Verify`, `AiImage`, `AiAgent` + `InSession`, `AiPlaybook`, Cloud + zero-key CLI connectors `claude`/`codex`/`agy`/`gemini`, and `Koan:Providers` routing), vector, storage, media, Communication, MCP, or Canon pieces required by that journey.
4. Reference those capabilities and keep one `AddKoan()` composition (for instant single-file spikes on .NET 10, `dotnet run app.cs` works without a `.csproj`).
5. Put real policy—authorization, routing, tenant isolation, retries, prompts, recipes—at its owning boundary.
6. Exercise the public journey, selected composition, and one useful corrective failure.

For an existing application, preserve routes, payloads, identity behavior, database names, data, and topology unless the request changes them. Adopt one aggregate or capability first; do not rename the application's language merely to resemble an example.

## A good first slice

A developer can narrate the stack in business language, every referenced piece participates, the chosen provider is visible, one public journey works, and a missing or denied dependency fails usefully.
