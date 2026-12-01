---
type: RECIPE
recipe: adopt-and-migrate-legacy-databases
title: "Adopt and migrate legacy SQL databases"
domain: data
status: current
last_updated: 2026-12-01
audience: [ai-agents, developers]
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-01
  status: reviewed
  scope: docs/recipes/adopt-and-migrate-legacy-databases.md - verified against StorageAttribute.cs, StorageLayout.cs, EffectiveStoragePolicy.cs, EntityStoragePolicies.cs, Data.Schema.cs, EntitySchemaStatics.cs, RelationalColumnsMapping.cs, RelationalColumnCodecs.cs, RelationalRepositoryBase.Schema.cs, DefaultRouteTransitionService.cs, DataCutoverOptions.cs, McpStoragePolicy.cs, and SchemaToolset.cs
gets_you: "Bind existing flat SQL tables with no Json column to ordinary Entities, protect legacy tables as read-only across Data, HTTP, OpenAPI, client.mjs, and MCP, inspect catalog bindings without reading rows, and cut over to a Koan Document store."
works_if: "You have a pre-existing EF Core or SQL database table you want Koan to query, expose, or migrate without adding a Json column or rewriting application code."
costs: "Nothing extra to operate for read-only or in-place binding (catalog metadata is read once per host shape). Cutover requires a single-host maintenance window with external writers stopped and an empty Managed + ReadWrite target."
ingredients:
  - "one | [Storage(Layout = StorageLayout.Columns, ReadOnly = ...)], TEntity.Schema.Investigate, and ReadOnly storage policy | Sylin.Koan.Data.Core"
  - "one | relational entity store (CoreOnly-proven on SQLite and DuckDB; container-lane coverage for PostgreSQL, CockroachDB, MySQL, SQL Server, and Firebird) | Sylin.Koan.Data.Connector.Sqlite, Sylin.Koan.Data.Connector.DuckDb, Sylin.Koan.Data.Connector.Postgres, Sylin.Koan.Data.Connector.Cockroach, Sylin.Koan.Data.Connector.MySql, Sylin.Koan.Data.Connector.SqlServer, Sylin.Koan.Data.Connector.Firebird"
  - "optional | read-only HTTP 405, OpenAPI 3.1, and /_koan/client.mjs projections | Sylin.Koan.Web, Sylin.Koan.Web.OpenApi"
  - "optional | read-only MCP tool hiding and koan_schema_investigate | Sylin.Koan.Mcp, Sylin.Koan.Mcp.Operations"
  - "optional | verified cutover from Columns to a Document target (SQLite, DuckDB, PostgreSQL, or MongoDB) | Sylin.Koan.Data.Cutover, Sylin.Koan.Data.Connector.Mongo"
---

# Adopt and migrate legacy SQL databases

Bind an Entity directly to an existing EF Core or legacy SQL table with plain native columns and no
`Json` column, protect it as read-only across every surface, inspect how its columns bind from
catalog metadata alone, and optionally cut over to a Koan Document store without changing your
Entity queries or controllers.

## When this is the answer

"We already have an Entity Framework Core `customers` table in SQLite or PostgreSQL and cannot add a
`Json` column to it."
"We want to expose legacy tables safely as read-only over REST and MCP first, inspect any column
mismatches without touching row data, and later migrate those rows into a Koan-managed Document
database."

## Assembly

Reference `Sylin.Koan.App` (or `Sylin.Koan.Data.Core`) and your relational connector, plus
`Sylin.Koan.Data.Cutover` when you are ready to move data to a new default store:

```powershell
dotnet add package Sylin.Koan.App
dotnet add package Sylin.Koan.Data.Connector.Sqlite
dotnet add package Sylin.Koan.Data.Cutover
```

### 1. Bind an existing table (`StorageLayout.Columns` and `[Column]`)

Configure the legacy source with `StorageLifecycle: "External"` so Koan never creates, alters, or
drops tables on it. Declare `[Storage(Name = "customers", Layout = StorageLayout.Columns)]` on the
Entity (or set `Layout: "Columns"` on the source in configuration):

```csharp
using System.ComponentModel.DataAnnotations.Schema; // [Column]
using Koan.Data.Abstractions.Annotations;           // [Storage], StorageLayout
using Koan.Data.Core.Model;                         // Entity

public enum CustomerTier { Free = 0, Silver = 1, Gold = 2 }

[Storage(Name = "customers", Layout = StorageLayout.Columns)]
public class Customer : Entity
{
    public string DisplayName { get; set; } = "";            // fold tier -> display_name

    public CustomerTier Tier { get; set; }                   // enum -> enum-integer codec on INTEGER

    [Column("bal_cents")]
    public long? Balance { get; set; }                       // declared tier -> bal_cents

    public DateTime CreatedUtc { get; set; }                 // fold tier -> created_utc

    public List<string> Tags { get; set; } = [];             // fold tier -> tags (JSON text)
}
```

How `StorageLayout.Columns` binds to the database catalog:

- **One property, one native column.** Koan reads the catalog once per `(entity, source)` on first
  use and compiles a `Columns` plan. No `Json` column is expected or created (`RelationalTableOwnership.Foreign`).
- **Name precedence.** For each persisted property, Koan resolves the physical column in order:
  1. `[Column("...")]` or property `[StorageName("...")]`
  2. Exact CLR property name
  3. Case-insensitive match
  4. Snake/Pascal fold (`DisplayName` matches `display_name`)
  5. Prior names declared with `[RenamedFrom("...")]`
- **Primary key binding.** `Entity` (`string` `Id`) or `Entity<TKey>` (`int`, `long`, `Guid`) binds
  the table's single-column primary key, including SQLite `INTEGER PRIMARY KEY` rowid aliases and
  identity/sequence columns (`IStoreGeneratedIdentity`).
- **Automatic codecs.** Koan selects a codec from the property's CLR type and the column family
  (`bool-integer`, `enum-integer`, `guid-text`, `datetime-utc`, `dto-utc`, `dateonly-datetime`,
  `timeonly-timespan`, `json-text`) and records query pushdown traits (`Filterable`, `Rangeable`,
  `Orderable`).
- **Framework shielding.** Koan's own infrastructure entities (`KoanOutboxEntry`, `JobRecord`, and
  siblings marked `[FrameworkEntity]`) ignore source-level `Layout` and `ReadOnly` settings so
  setting `Layout=Columns` on `Default` never breaks Koan's outbox or job ledger.
- **No silent `Json` addition on Document entities.** If a convention `Document` entity meets an
  existing table that has no `Json` column on a `Managed` + `ReadWrite` source, Koan refuses with
  `koan.data.schema.foreign-table` instead of adding a `Json` column.

### 2. Protect the table as read-only (`[Storage(ReadOnly = true)]` and source keys)

Declare `[Storage(ReadOnly = true)]` on the Entity or `Koan:Data:Sources:{source}:ReadOnly=true` in
configuration to make writes fail closed everywhere:

```csharp
[Storage(Name = "customers", Layout = StorageLayout.Columns, ReadOnly = true)]
public class Customer : Entity
{
    public string DisplayName { get; set; } = "";
    public CustomerTier Tier { get; set; }
    [Column("bal_cents")] public long? Balance { get; set; }
    public DateTime CreatedUtc { get; set; }
    public List<string> Tags { get; set; } = [];
}
```

Read-only precedence (first match wins):

1. `Koan:Data:Sources:{s}:Access=ReadOnly` — hard ceiling that nothing loosens.
2. `[FrameworkEntity]` shield — ignores `Koan:Data:Sources:{s}:ReadOnly` on framework entities.
3. `Koan:Data:Sources:{s}:ReadOnly` (`true` or `false`) — overrides `[Storage(ReadOnly = ...)]` per
   source (for example, `ReadOnly=false` on a cutover target lets a `[Storage(ReadOnly = true)]`
   Entity become writable after migration without changing code).
4. `[Storage(ReadOnly = true)]` on the concrete Entity root (not inherited from abstract bases;
   variants take their root's policy).
5. Default — writable.

One decision governs every surface (`EffectiveStoragePolicy` / `EntityStoragePolicies.For`):

- **Data pipeline:** `Save`, `Insert`, `UpsertMany`, `Batch`, `Remove`, `RemoveAll`, `DeleteWhere`,
  `ReplaceIf`, `Patch`, and `Clear` throw `StorageReadOnlyException` (`koan.data.storage.read-only-refused`)
  before validation, write-stamps, or identity assignment. Parent deletes that would cascade or
  set null on a read-only child are refused before any row changes, and `[Ttl]` background purges
  skip read-only entities.
- **HTTP (`Sylin.Koan.Web`):** write endpoints (`POST`, `PUT`, `PATCH`, `DELETE`, `/bulk`, `/all`,
  and `POST /{id}/{verb}` state transitions) answer **`405 Method Not Allowed`** with header
  `Allow: GET, HEAD` and Problem code `koan.data.storage.read-only-refused`, after authentication/authorization
  checks (`401`/`403`) and before model binding.
- **Client and access projections:** `Koan-Access` headers and access manifests report read-only
  (`write` and `remove` omitted), and `/_koan/client.mjs` omits write, patch, delete, and
  transition helpers for the read-only Entity.
- **OpenAPI (`Sylin.Koan.Web.OpenApi`):** write operations for the read-only Entity are excluded from
  `/openapi/v1.json`.
- **MCP (`Sylin.Koan.Mcp`):** mutation tools for the read-only Entity are hidden from `tools/list`
  and catalog resources for every caller (including STDIO), and direct calls return `read_only`.

### 3. Inspect schema bindings without reading rows (`Customer.Schema.Investigate`)

Before running queries or planning a cutover, inspect how Koan binds the Entity from catalog
metadata alone:

```csharp
using Koan.Data.Abstractions.Diagnostics;

SchemaInvestigationReport report = await Customer.Schema.Investigate(ct);

Console.WriteLine($"Paradigm={report.Paradigm}, Layout={report.Layout}, ReadOnly={report.ReadOnly}");
Console.WriteLine($"Reads={report.ReadsServiceable}, Writes={report.WritesServiceable}");

foreach (var finding in report.Findings)
    Console.WriteLine($"[{finding.Severity}] {finding.Code} ({finding.Subject}): {finding.Detail}");
```

`Schema.Investigate` never reads a row, never takes a count, never issues DDL, and never triggers
provisioning or readiness:

- **`Paradigm`** reports `RelationalFlatColumns`, `RelationalDocument`, `Absent`, `DocumentStore`,
  `KeyValue`, or `Unknown`.
- **`Properties`** lists every property's `State` (`Bound`, `BoundByAlias`, `ReadOnly`, `Unbound`,
  `Ambiguous`, `NotPersisted`, `InDocument`), matched `Column`, resolution `Rule`, `Encoding`,
  pushdown traits (`Filterable`, `Rangeable`, `Orderable`), and any `Caveat`.
- **`Columns`** lists every physical column in catalog order with `BoundTo` (`null` when unmapped)
  and a `SuggestedProperty` C# snippet for unmapped columns.
- **`SuggestedEntitySource`** generates a starter C# Entity class for flat tables and dry runs.
- **Diagnostics surfaces:** in Development, Studio exposes `GET /_koan/studio/schema?entity=Customer`;
  in MCP operations, enabling `Koan:Mcp:Operations:Schema=true` exposes `koan_schema_investigate`
  for callers holding an `@ops:schema` grant.

### 4. Cut over from a legacy SQL table to a Koan Document store

Once reads are clean, migrate into an empty `Managed + ReadWrite` target configured with
`Layout: "Document"`. If the Entity is marked `[Storage(ReadOnly = true)]` to protect the legacy
database, set `ReadOnly: false` on the target source so the application becomes writable after
cutover without editing the Entity class.

Legacy databases almost always have tables Koan does not model (such as `__EFMigrationsHistory`)
and columns you deliberately omit from the Entity (such as `customers.legacy_flag`). Acknowledge
both under `Koan:Data:Cutover` so `Plan()` admits the migration while leaving those unmodeled
artifacts behind:

```json
{
  "Koan": {
    "Data": {
      "Sources": {
        "Default": {
          "Adapter": "sqlite",
          "ConnectionString": "Data Source=./data/legacy.db",
          "StorageLifecycle": "External",
          "Access": "ReadWrite",
          "Layout": "Columns"
        },
        "Next": {
          "Adapter": "sqlite",
          "ConnectionString": "Data Source=./data/next.db",
          "StorageLifecycle": "Managed",
          "Access": "ReadWrite",
          "Layout": "Document",
          "ReadOnly": false
        }
      },
      "Cutover": {
        "WriterOwnership": "HostExclusiveOrExternallyQuiesced",
        "AcknowledgedSourceContainers": [ "__EFMigrationsHistory" ],
        "AcknowledgedUnmappedColumns": [ "customers.legacy_flag" ]
      }
    }
  }
}
```

Plan, inspect blockers, and execute the cutover from the single host owning the maintenance window:

```csharp
using Koan.Data.Core;
using Koan.Data.Cutover;

var transition = Data.Source("Next").PromoteToDefault();
var plan = await transition.Plan(ct);

if (!plan.CanRun)
    throw new DefaultRouteTransitionRejectedException(plan);

var receipt = await transition.Run(ct);
```

- **SQLite (`Columns`) to SQLite (`Document`)** is **CoreOnly-proven**: verified in the Docker-free
  suite (`ColumnsSourceCutoverSpec`), leaving the legacy file untouched (zero DDL, no `__koan_store`
  marker table) and activating `Next` durably in `.Koan/data/active-route.json`.
- **SQLite (`Columns`) to MongoDB (`Document`) or PostgreSQL (`Document`)** uses the same
  `Layout: "Document"` and `ReadOnly: false` configuration on the `"Mongo"` or `"Postgres"` target
  source and is **Docker-lane-proven** (container suites). Note that MongoDB stores timestamps at
  millisecond precision: if a legacy SQLite row holds sub-millisecond 7-fractional-digit `created_utc`
  values, canonical verification refuses activation so precision loss is never hidden.

Depth: [Brownfield columns capability](../capabilities/data/brownfield-columns.md) ·
[Store cutover](../capabilities/data/store-cutover.md) ·
[Default-route cutover guide](../guides/data/default-route-cutover.md).

## Prove it

1. **Behavior** — bind a pre-seeded `customers` table with `StorageLayout.Columns` and
   `ReadOnly = true`, verify `Customer.Get(...)` and `Customer.Where(...)` hydrate native values and
   HTTP `POST`/`PUT`/`PATCH`/`DELETE` return `405` (`Allow: GET, HEAD`), then run
   `Customer.Schema.Investigate(ct)` and verify `Paradigm == SchemaParadigm.RelationalFlatColumns`,
   `ReadsServiceable == true`, and zero row I/O.
2. **Composition** — inspect `/.well-known/Koan/facts` (or `koan://facts`) for
   `koan.data.storage.layout`, `koan.data.storage.read-only`, and `koan.data.schema.columns`, and
   after running `Data.Source("Next").PromoteToDefault().Run(ct)`, confirm the restarted host serves
   `Customer` as writable from `Next` (`writable-source-setting`) with the legacy database untouched.
3. **Correction** — omit `AcknowledgedSourceContainers` or `AcknowledgedUnmappedColumns` and verify
   `Plan(ct)` blocks with `koan.data.cutover.source-inventory` or `koan.data.cutover.columns-unmapped`;
   set `Layout=Columns` on the target and verify `Plan(ct)` blocks with `koan.data.cutover.columns-target`.

## Boundaries

- **String keys only for Cutover:** default-route cutover supports string-keyed Entity roots (`Entity`)
  only; `Entity<int>`, `Entity<long>`, and `Entity<Guid>` roots are refused by `Plan()` with
  `koan.data.cutover.key-unsupported`.
- **SQL Server is not a Cutover source** in this release (`Sylin.Koan.Data.Connector.SqlServer` does
  not expose `IDataSourceStatusInspector`).
- **No Koan-created flat tables:** Koan never creates, alters, indexes, or truncates a `Columns`
  table (`RelationalTableOwnership.Foreign`). Cutover targets must use `Layout=Document`.
- **`DateTimeOffset`-as-`TEXT` comparisons and naive timestamps refused:** `DateTimeOffset` stored in
  a `TEXT` column on stores whose driver writes text scalars (such as SQLite) supports hydration only
  and refuses filter/range/order pushdown (`filter-unsupported` / `aggregate-unsupported`);
  `DateTimeOffset` bound to a naive `TIMESTAMP` (no offset) or `Unknown`-family column is refused at
  bind (`koan.data.columns.naive-timestamp-zone-required`) — map it as `DateTime` or use a
  timezone-aware column such as `timestamptz`.
- **Managed fields, TTL, lexical search, and analytics refused:** `[Timestamp]`, `[CreatedAt]`,
  `[UpdatedAt]`, `[Ttl]`/`[ExpiresAfter]`, `[Searchable]`, `[Required]` indexes, polymorphic
  families, ambient partitions, and `Sylin.Koan.Data.Analytics` composition are refused on
  `StorageLayout.Columns`; `RemoveAll(RemoveStrategy.Fast)` is also refused to protect triggers and
  identity state.
- **Declared `[Stored]` encodings and row converters arrive next:** per-property `[Stored]`
  encodings (for example `"Y"`/`"N"` booleans, date formats, epoch integers, naive-timestamp `Zone`
  binding) and multi-column `EntityRowConverter<TEntity>` are not yet shipped in this step and
  arrive in the next release increment.

## Interacts with

**Named sources and cutover.** Configure `Layout`, `ReadOnly`, and `StorageLifecycle` per source in
[named sources](../capabilities/data/named-sources.md), and review maintenance-window requirements in
[store cutover](../capabilities/data/store-cutover.md) and
[default-route cutover](../guides/data/default-route-cutover.md).

**Schema evolution on Document stores.** Once data moves to a `Layout=Document` store, property
renames and TTL work via `[RenamedFrom]` and `[Ttl]` — see
[expire and evolve records](expire-and-evolve-records.md).
