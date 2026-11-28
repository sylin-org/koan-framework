---
type: RECIPE
recipe: expire-and-evolve-records
title: "Expire temporary records and evolve entity schemas"
domain: data
status: current
last_updated: 2026-11-28
audience: [ai-agents, developers]
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: passed
  scope: docs/recipes/expire-and-evolve-records.md - verified against TtlAttribute.cs, ExpiresAfterAttribute.cs, TtlWriteStamp.cs, TtlReadFilterContributor.cs, TtlPurgeService.cs, EntitySchemaStatics.cs, RelationalMappingReads.cs, MongoRepository.Aggregates.cs, and EntityAnnotationAnalyzer.cs
gets_you: "Millisecond-accurate [Ttl] record expiration across all 14 stores, plus zero-downtime property renames with [RenamedFrom] and bounded TEntity.Schema.Backfill."
works_if: "Your Entities hold expiring sessions, tokens, or staging rows, or you need to rename persisted properties without breaking live reads and queries."
costs: "Nothing extra to operate. Non-native TTL stores run an in-process background purge sweep; [RenamedFrom] adds zero runtime cost to unaliased Entities."
ingredients:
  - "one | [Ttl], [ExpiresAfter], [RenamedFrom], TEntity.Schema.Backfill, and KOAN014/KOAN016 | Sylin.Koan.Data.Core"
  - "one | entity store, user's choice (native TTL on MongoDB/Redis; portable read-filter + purge on SQL and all other stores) | Sylin.Koan.Data.Connector.Sqlite, Sylin.Koan.Data.Connector.Postgres, Sylin.Koan.Data.Connector.SqlServer, Sylin.Koan.Data.Connector.MySql, Sylin.Koan.Data.Connector.Mongo, Sylin.Koan.Data.Connector.Redis, Sylin.Koan.Data.Connector.InMemory, Sylin.Koan.Data.Connector.Json"
  - "optional | deterministic FakeTimeProvider clock testing via KoanWebTestHost.AdvanceTime(...) | Sylin.Koan.Testing.Hosting"
---

# Expire temporary records and evolve entity schemas

Declare `[Ttl]` + `[ExpiresAfter("24h")]` to expire records consistently across every store, and
declare `[RenamedFrom("OldPropertyName")]` to rename Entity properties without downtime or manual
migration scripts.

## When this is the answer

"Sessions and OTP codes must vanish after 24 hours on both SQLite in dev and MongoDB in prod."
"We renamed `FullName` to `DisplayName` on `Customer` and cannot afford downtime or broken `Where`
queries while old documents are still on disk."

## Assembly

No extra packages beyond `Sylin.Koan.App` (or `Sylin.Koan.Data.Core`) and your data connector:

```powershell
dotnet add package Sylin.Koan.App
dotnet add package Sylin.Koan.Data.Connector.Sqlite
```

### 1. Universal TTL expiration (`[Ttl]` and `[ExpiresAfter]`)

Mark one temporal property (`DateTimeOffset`, `DateTimeOffset?`, `DateTime`, or `DateTime?`) with
`[Ttl]` and set its default lifetime with `[ExpiresAfter("24h")]` (on the property or the class;
also accepts integer seconds like `[ExpiresAfter(900)]`):

```csharp
using Koan.Data.Abstractions.Annotations; // [Ttl], [ExpiresAfter]
using Koan.Data.Core.Model;

public class LoginSession : Entity
{
    public string UserId { get; set; } = "";

    [Ttl, ExpiresAfter("24h")]
    public DateTimeOffset ExpiresAt { get; set; }
}
```

Compile-time analyzer **`KOAN014`** rejects `[Ttl]` on non-temporal types (`string`, `int`, `TimeSpan`).
At runtime, three built-in components enforce identical semantics across all 14 stores:

1. **Stamp on write (`TtlWriteStamp`, priority 110):** Stamping unset `[Ttl]` properties using
   `EntityContext.Clock.GetUtcNow()` plus `[ExpiresAfter]` duration (and normalizing `DateTime` to UTC).
2. **Instant read invisibility (`TtlReadFilterContributor`):** Folds `ExpiresAt == null || ExpiresAt > now`
   into queries so expired rows become invisible at the exact millisecond of expiry — even before any
   background sweep runs.
3. **Physical cleanup (`TtlPurgeService` vs native indexes):** On MongoDB and Redis
   (`DataCaps.Retention.TtlIndex`), Koan provisions native TTL indexes. On SQLite, PostgreSQL, SQL
   Server, MySQL, `InMemory`, `Json`, and other stores, `TtlPurgeService` deletes expired rows in
   bounded batches (`Koan:Data:TtlPurge:Enabled`, `Interval`, `BatchSize`).

```json
{
  "Koan": {
    "Data": {
      "TtlPurge": {
        "Enabled": true,
        "Interval": "00:01:00",
        "BatchSize": 500
      }
    }
  }
}
```

Test expiry deterministically without `Task.Delay` using `KoanWebTestHost` (`Sylin.Koan.Testing.Hosting`):

```csharp
using Koan.Testing.Integration;

await using var host = await KoanWebTestHost.Start();
var client = host.AsUser("alice", roles: ["member"]);

await client.PostAsJsonAsync("/api/login-sessions", new { userId = "alice" });
host.AdvanceTime(TimeSpan.FromHours(25)); // advances DI TimeProvider & EntityContext.Clock

var visible = await client.GetFromJsonAsync<LoginSession[]>("/api/login-sessions");
// visible is empty immediately at 25h
```

### 2. Zero-ceremony schema evolution (`[RenamedFrom]` and `TEntity.Schema.Backfill`)

When renaming a property, stack one or more `[RenamedFrom("...")]` attributes on the canonical
property:

```csharp
public class Customer : Entity
{
    [RenamedFrom("FullName")]
    [RenamedFrom("CustomerName")]
    public string DisplayName { get; set; } = "";

    public string Email { get; set; } = "";
}
```

Compile-time analyzer **`KOAN016`** emits a compiler error if a `[RenamedFrom]` value is empty,
matches an existing property on the hierarchy, or is claimed by two properties on the same entity.

- **Transparent reads and queries before backfill:** Entities without `[RenamedFrom]` pay zero
  overhead. When `[RenamedFrom]` is present, JSON deserialization falls back to legacy keys on read,
  relational queries and computed columns emit `COALESCE(current_path, alias_1, ...)`, and MongoDB
  aggregates emit `$ifNull` across prior names — so `Customer.Where(c => c.DisplayName == "Ada")`
  finds both migrated and unmigrated rows.
- **Canonical writes:** Saving a loaded record writes only the canonical property name (`DisplayName`).
- **Bounded batch backfill:** Converge historical rows in batches at any time:

```csharp
SchemaBackfillResult receipt = await Customer.Schema.Backfill(batchSize: 500, ct);
Console.WriteLine($"Scanned={receipt.Scanned}, Migrated={receipt.Migrated}, Skipped={receipt.Skipped}, Provider={receipt.Provider}");
```

Inspect active declarations, unmigrated alias drift, and the latest backfill receipt in
`/.well-known/Koan/facts` (or `koan://facts`) via `koan.data.schema.aliases`,
`koan.data.schema.drift`, and `koan.data.schema.backfill`.

Depth: [Entity capabilities how-to](../guides/entity-capabilities-howto.md) ·
[Testing your app](../guides/testing-your-app.md) ·
[Entity reference](../reference/data/index.md).

## Prove it

1. **Behavior** — create a `LoginSession` without setting `ExpiresAt`, confirm `TtlWriteStamp`
   stamped `now + 24h`, call `host.AdvanceTime(TimeSpan.FromHours(25))`, and assert reads return
   nothing; insert a legacy document holding `"FullName": "Ada"`, query `Customer.Where(c => c.DisplayName == "Ada")`,
   then run `await Customer.Schema.Backfill(batchSize: 500, ct)` and assert `Migrated >= 1`.
2. **Composition** — inspect `/.well-known/Koan/facts` to confirm `koan.data.schema.aliases`,
   `koan.data.schema.drift`, and `koan.data.schema.backfill` reflect the rename and completed backfill.
3. **Correction** — verify `KOAN014` flags `[Ttl]` on a `string` property and `KOAN016` errors when
   two properties declare `[RenamedFrom("SameOldName")]` or alias an existing property name.

## Boundaries

- `TtlReadFilterContributor` hides expired rows immediately, while physical disk reclamation on
  non-native stores runs on `TtlPurgeService`'s interval (`1m` default, `500` rows per batch).
- `[RenamedFrom]` preserves data across property renames on the same Entity; moving data across
  different Entity types or different stores requires cutover or a migration job.
- `Entity.Schema.Backfill` rewrites rows that carried legacy keys in batches; do not remove
  `[RenamedFrom]` until `koan.data.schema.drift` confirms zero legacy rows remain.

## Interacts with

**Entity stores and cutover.** Both `[Ttl]` and `[RenamedFrom]` follow your Entity across SQLite,
PostgreSQL, SQL Server, MySQL, MongoDB, Redis, `InMemory`, and `Json` — see
[store and expose](store-and-expose.md) and [harden for production](harden-for-production.md).

**Testing.** `KoanWebTestHost.AdvanceTime(...)` drives `TtlReadFilterContributor` and
`Schedule.Every` deterministically without wall-clock sleeps — see [know it works](know-it-works.md).
