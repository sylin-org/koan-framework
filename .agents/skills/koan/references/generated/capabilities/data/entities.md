---
type: REFERENCE
domain: data
title: "Entity capability hooks"
audience: [ai-agents, developers]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: passed
  scope: cold-executed by an external agent on the SQLite path against published packages (App + Data.Connector.Sqlite) via store-and-expose — create/query/get over HTTP with persistence across restart, plus the fail-fast correction when a configured adapter is unavailable
---

# Entity capability hooks

Start here when a request names a business thing. `Entity` is not merely a database row: it is the
shared application vocabulary that persistence, policy, HTTP, jobs, events, AI, storage, and agent
surfaces reuse.

```csharp
public class Todo : Entity
{
    public string Title { get; set; } = "";
    public bool Done { get; set; }
}

var todo = await new Todo { Title = "Ship it" }.Save(ct);
var open = await Todo.Where(item => !item.Done).ToList(ct);
```

## You need

| Piece | Package | Note |
|---|---|---|
| Koan application and Entity semantics | the application or foundation bundle | call `AddKoan()` once |
| One Entity store | [choose by topology](entity-stores.md) | ordinary Entity verbs need one elected route |
| Only the hooks the outcome needs | follow the routes below for exact package identifiers | a hook is not active because its name appears here |

## Route by what the Entity must do

| Need | Hook on or around the Entity | Continue at |
|---|---|---|
| Save, get, filter, project, aggregate, sort, page, stream, count, or remove | `Save`, `Get`, `Where` (`EntityScope<T>`), `Select` (`EntityProjectionScope<T, TResult>`), `Exists`, `Sum`, `Avg`, `Min`, `Max`, `Sort`, `Page`, `Stream`, `Count`, `Remove` | [choose an Entity store](entity-stores.md) |
| Normalize string fields, evolve schemas, enforce uniqueness, or ignore computed members | `[Trim]`, `[Lowercase]`, `[Uppercase]`, `[RenamedFrom("OldName")]` (`TEntity.Schema.Backfill`), `[Unique]` (`409`), `[IgnoreStorage]` | [field hygiene](field-hygiene.md) |
| Validate fields, expire rows, and enforce optimistic concurrency | DataAnnotations, `IValidatableObject`, `Lifecycle.Rule`, `[Ttl]`/`[ExpiresAfter]`, `[Version]` (`ETag` / `If-Match`) | [Entity HTTP API](../web/entity-api.md) |
| Search by ranked keywords or hybrid vector+keyword | `[Searchable]`, `Search(...)`, `SearchScored(...)`, `Where(...).Search(...)` | [progressive search](search.md) |
| Declare state machines, guards, and commit-safe events/jobs | `IConfiguredEntity`, `Lifecycle.States(...)`, `Transition(...)`, `.Emits`, `.Enqueue<TJob>` | [state machines](state-machines.md) |
| Run atomic blocks, CAS mutations, or projected commands | `EntityContext.Atomic(...)`, `Entity.Mutate(...)`, `IPortableCommand<T>`, `[Command]` | [commands and atomicity](commands-and-atomicity.md) |
| Use a non-string identifier | `Entity<TKey>` | [Data reference](../../reference/data/index.md#the-application-vocabulary) |
| Keep several runtime shapes in one searchable set | one `Entity` root plus generated root variants | [polymorphic Entity family](../../reference/data/index.md#keep-a-polymorphic-family-in-one-set) |
| Relate a child to a parent (with optional delete behavior) | `[Parent<TParent>(OnDelete = ...)]`, `GetParent`, `GetChildren`, `.Include(...)` | [Entity relationships](relationships.md) |
| Enforce a rule around persistence | `T.Lifecycle.BeforeUpsert(...)` and the other load/upsert/remove phases | [Entity lifecycle](../../reference/data/entity-lifecycle.md) |
| Select an exceptional source, adapter, partition, or transaction | disposable `EntityContext` scopes | [context hooks](#context-hooks) |
| Isolate every operation to one customer | `using (Tenant.Use(id))` | [tenant isolation](../trust/tenant-isolation.md) |
| Cache ordinary reads | `[Cacheable(...)]` plus ordinary Entity verbs | [Entity cache](../state/cache.md) |
| Make removal recoverable | opt the Entity into soft deletion; keep ordinary `Remove()` | [recoverable deletion](recoverable-deletion.md) |
| Expose governed CRUD, search, transitions, and OpenAPI 3.1 | `EntityController<T>`, `[Command]`, `Sylin.Koan.Web.OpenApi` | [Entity HTTP API](../web/entity-api.md) · [OpenAPI 3.1](../web/openapi.md) |
| Declare who may read/write and protect sensitive fields | `[Access(...)]`, `EntityAccess<T>`, `[Privileged]`, `[Pii]`, `[Secret]` | [access rules](../trust/access-rules.md) · [field protection](../trust/field-protection.md) |
| Index and retrieve it by meaning | `[Embed(...)]` (or `[Embedding(...)]`), then `Entity.Ai.Search` / `Ai.Embed` + `Vector<T>.Search` | [semantic search](../ai/semantic-search.md) |
| Expose it to an outside agent | `[Mcp(...)]` | [Entity MCP surface](../agents/entity-mcp.md) |
| Announce a business occurrence | `entity.Events.Raise<TEvent>()` or commit-safe `Lifecycle.Emits(...)` | [Events and Transport](../work/events-and-transport.md) |
| Send a snapshot of current state | `entity.Transport.Send()` | [Events and Transport](../work/events-and-transport.md) |
| Own retryable or scheduled execution | `Entity, IKoanJob<T>` with static `Execute`, `Entity.Schedule.Every(...)` | [background Jobs](../work/background-jobs.md) |
| Own bytes or media derivatives with automatic GC | `BlobRef`, `MediaRef`, `StorageEntity`, `MediaEntity` | [Entity-owned files](../state/entity-files.md) · [media derivatives](../state/media-derivatives.md) |
| Reconcile imperfect arrivals into one trusted result | derive from `CanonEntity` | [Canon reconciliation](../records/canon.md) |

## The query filter vocabulary

`Todo.Where(predicate)` (along with `Todo.Query(predicate)`) and the HTTP `?filter=` surface accept the same closed operator vocabulary.
A filter names a field and one operator; the framework pushes what the selected store declared and
finishes the rest in memory, so answers converge across stores.

| Ask | DSL (`?filter=`) | LINQ |
|---|---|---|
| Equals / differs | `{"Done": false}`, `{"Level": {"$ne": 3}}` | `t => !t.Done`, `t => t.Level != 3` |
| Compare | `{"Level": {"$gte": 2}}` (also `$gt`, `$lt`, `$lte`, `$between`) | `t => t.Level >= 2` |
| Ordinal string range | `{"Id": {"$gte": "google.", "$lt": "google/"}}` | `t => string.CompareOrdinal(t.Id, "google.") >= 0 && string.CompareOrdinal(t.Id, "google/") < 0` (also `string.Compare(..., StringComparison.Ordinal)` and `t.Id.CompareTo(...)`, compared with a literal `0`) |
| In a set | `{"Tier": {"$in": ["Free","Pro"]}}` (`$nin` inverse) | `t => tiers.Contains(t.Tier)` |
| String starts/ends/substring | `{"Name": "ab*"}`, `{"Name": "*ab"}`, `{"Name": "*ab*"}` or `{"Name": {"$contains": "ab"}}` | `t => t.Name.StartsWith("ab")` / `EndsWith` / `Contains` |
| Element in a collection | `{"Tags": "urgent"}`, `{"Tags": {"$in": ["a","b"]}}`, `{"Tags": {"$all": ["a","b"]}}` | `t => t.Tags.Contains("urgent")` |
| **Substring inside a collection element** | `{"Ingredients": {"$like": "salt"}}` | `t => t.Ingredients.Any(i => i.Contains("salt"))` |
| Collection shape | `{"Tags": {"$size": 2}}`, `{"Tags": {"$nin": ["x"]}}` | — |
| Presence | `{"Score": {"$exists": true}}` | — |
| Combine | `{"$and": [...]}`, `{"$or": [...]}`, `{"$not": {...}}`, `{"$nor": [...]}` | `&&`, `\|\|`, `!` |

`$like` is valid only on a collection field (an element contains the substring); on a scalar string
the parser refuses it and names `$contains` as the correction. `$contains` keeps two meanings it
already had: substring on a scalar string, exact element match on a collection. String matching is
case-sensitive unless the filter carries `"$options": {"ignoreCase": true}`; stores that cannot
answer case-insensitively finish that part in memory. A store that cannot lower an operator still
answers correctly — the framework completes the filter after the store's part — and every adapter's
exact pushdown set is readable at runtime facts (`DataCaps.Query.Filter`).

String comparisons (`$gt`/`$gte`/`$lt`/`$lte` between strings) finished in memory are ordinal: UTF-16 code-unit
order, case-sensitive, so `"Banana" < "apple"`. SQLite matches that and answers `StartsWith` as a binary key or
index range. PostgreSQL, SQL Server, MySQL, and the document stores compare non-key strings under their own
collation, which may fold case or order punctuation differently. Do not rely on ordinal range results there
without testing the store you elect
([DATA-0186](../../decisions/DATA-0186-disjunctive-facet-counts-and-ordinal-string-range-filters.md)).

## Context hooks

Contexts are disposable, nestable exceptions around ordinary Entity calls. Keep the scope at the
business operation so unusual routing stays visible and restores automatically.

| Scope | Meaning | It does not mean |
|---|---|---|
| `EntityContext.Source("Published")` | use one configured named source | move the default or copy existing data |
| `EntityContext.Adapter("mongo")` | deliberately override the elected adapter | infer a package or guarantee provider parity |
| `EntityContext.Partition("north")` | route to one physical/logical partition ([when to partition](partitions.md#when-to-partition-lifecycle-temperature-never-active-taxonomy)) | authorize a tenant |
| `await EntityContext.Atomic(async ct => ...)` | run inside a native `Hold` when the route supports `write.heldTransaction` (SQLite), or a coordinated deferred scope elsewhere, auto-committing on completion | provide cross-route or cross-provider atomicity |
| `EntityContext.Transaction("publish")` | defer supported work (`Save`, `Patch`, `Remove`) and commit it in one native transaction where the one route it targets declares `write.atomicCommit` (SQLite), sequentially elsewhere | provide cross-route or cross-provider atomicity |
| `EntityContext.Transaction("publish", TransactionGuarantee.Atomic)` | require that native transaction, refusing any operation that cannot join it | make a provider atomic that is not |
| `await EntityContext.Hold("publish", ct)` | hold that native transaction from the start of the scope where the route declares `write.heldTransaction` (SQLite): reads see the scope's writes, writes act when issued, and other writers wait | hold it for long, or cover a second route |
| `Data<Ledger, string>.Hold("ledger", ct)` | hold the route the entity is stored on, whatever the ambient context names, or answer null where that route does not declare `write.heldTransaction`, so the caller runs without one | cover a second route |
| `await new Publish(id).Send(ct)` / `.SendPortable(ct)` | run `ICommand<T>` in a strict `Hold` (`Send`) or portably via `IPortableCommand<T>` / `SendPortable()` (falling back to a coordinated deferred scope on non-hold routes) | cover a second route, or end its own hold |
| `await Todo.Mutate(id, m => m.Inc(t => t.Retries))` | run a held transaction or bounded `[Version]` CAS retry loop (`Set`, `Inc`, `Append`, `RemoveItem`) | span multiple entities |
| `await Event.Log.WaitPast(seen, bound, ct)` | wait, for at most `bound`, until a sequence's committed head passes `seen`, and answer the head (`Event.Log.Head(ct)` answers it at once) | learn of another process's commit before its bound, or keep a head per partition, source or tenant |
| `Tenant.Use("acme")` | apply the ambient tenant boundary across participating pillars | create or authenticate the tenant |
| `EntityContext.NoCache()` / `RefreshCache()` | bypass or refresh the Entity cache for this scope | change durable truth |

For the complete context and transaction grammar, use the
[Entity capabilities guide](../../guides/entity-capabilities-howto.md#7-context-routing-partitions-sources-and-adapters).

## The constraint box

> **The constraint:** Capabilities compose at the common Entity boundary, but they do not erase one
> another's rules. Lifecycle is not an Event bus; a partition is not tenancy; MCP exposure is not
> authorization; a Job is not exactly-once execution; one Entity syntax does not promise provider
> parity. Follow every selected hook and inherit its constraint before calling the solution complete.

## Leaves

- **Pasteable build:** [store and expose](../../recipes/store-and-expose.md)
- **Tested contract:** [Data reference](../../reference/data/index.md)
- **Runnable composition:** [FirstUse](https://github.com/sylin-org/koan-framework/blob/main/samples/FirstUse/README.md)
- **Compound receipts:** [solution compositions](../solutions.md)
