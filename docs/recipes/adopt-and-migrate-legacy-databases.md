---
type: RECIPE
recipe: adopt-and-migrate-legacy-databases
title: "Adopt and migrate legacy SQL databases"
domain: data
status: current
last_updated: 2026-12-02
audience: [ai-agents, developers]
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-01
  status: reviewed
  scope: docs/recipes/adopt-and-migrate-legacy-databases.md - verified against StorageAttribute.cs, StorageLayout.cs, EffectiveStoragePolicy.cs, EntityStoragePolicies.cs, Data.Schema.cs, EntitySchemaStatics.cs, RelationalColumnsMapping.cs, RelationalColumnCodecs.cs, RelationalRepositoryBase.Schema.cs, DefaultRouteTransitionService.cs, DataCutoverOptions.cs, McpStoragePolicy.cs, SchemaToolset.cs, StoredAttribute.cs, StoredValueAttribute.cs, RowConverterAttributeOfT.cs, EntityRowConverter.cs, IRowConverterColumns.cs, StoredValueException.cs, RelationalStoredCodecs.cs, and RelationalRowTransform.cs
gets_you: "Bind existing flat SQL tables with no Json column to ordinary Entities, declare how legacy columns encode values ('Y'/'N' booleans, date formats, epochs, enum codes, padded text, naive wall times) and how several columns form one property, protect legacy tables as read-only across Data, HTTP, OpenAPI, client.mjs, and MCP, inspect catalog bindings without reading rows, and cut over to a Koan Document store."
works_if: "You have a pre-existing EF Core or SQL database table you want Koan to query, expose, or migrate without adding a Json column or rewriting application code."
costs: "Nothing extra to operate for read-only or in-place binding (catalog metadata is read once per host shape). Cutover requires a single-host maintenance window with external writers stopped and an empty Managed + ReadWrite target."
ingredients:
  - "one | [Storage(Layout = StorageLayout.Columns, ReadOnly = ...)], TEntity.Schema.Investigate, and ReadOnly storage policy | Sylin.Koan.Data.Core"
  - "optional | [Stored(...)] declared encodings, [StoredValue] enum codes, custom codecs, multi-column row converters (RowConverterAttribute, EntityRowConverter), and StoredValueException | Sylin.Koan.Data.Abstractions"
  - "one | relational entity store (CoreOnly-proven on SQLite and DuckDB; container-lane coverage for PostgreSQL, CockroachDB, MySQL, SQL Server, and Firebird) | Sylin.Koan.Data.Connector.Sqlite, Sylin.Koan.Data.Connector.DuckDb, Sylin.Koan.Data.Connector.Postgres, Sylin.Koan.Data.Connector.Cockroach, Sylin.Koan.Data.Connector.MySql, Sylin.Koan.Data.Connector.SqlServer, Sylin.Koan.Data.Connector.Firebird"
  - "optional | read-only HTTP 405, OpenAPI 3.1, and /_koan/client.mjs projections | Sylin.Koan.Web+Sylin.Koan.Web.OpenApi"
  - "optional | read-only MCP tool hiding and koan_schema_investigate | Sylin.Koan.Mcp+Sylin.Koan.Mcp.Operations"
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
  `Ambiguous`, `NotPersisted`, `InDocument`, `Converted`), matched `Column`, resolution `Rule`, `Encoding`,
  pushdown traits (`Filterable`, `Rangeable`, `Orderable`), and any `Caveat`.
- **`Columns`** lists every physical column in catalog order with `BoundTo` (`null` when unmapped)
  and a `SuggestedProperty` C# snippet for unmapped columns.
- **`SuggestedEntitySource`** generates a starter C# Entity class for flat tables and dry runs.
- **Diagnostics surfaces:** in Development, Studio exposes `GET /_koan/studio/schema?entity=Customer`;
  in MCP operations, enabling `Koan:Mcp:Operations:Schema=true` exposes `koan_schema_investigate`
  for callers holding an `@ops:schema` grant.

### 4. Declare legacy encodings (`[Stored(...)]`) and handle unrecognized values

Legacy tables rarely store values the way a fresh schema would: `'Y'`/`'N'` flags, `'20240301'`
dates, epoch milliseconds, one-letter status codes, `CHAR(n)` padding, empty strings meaning null,
and naive wall times. When the automatic codec refuses such a column at bind (for example
`koan.data.columns.temporal-integer-ambiguous` or `naive-timestamp-zone-required`), declare the
encoding on the property instead of changing the table:

```csharp
using Koan.Data.Abstractions.Annotations; // [Storage], [Stored], [StoredValue], StoredEpoch, StoredEnumForm
using Koan.Data.Core.Model;               // Entity

public enum AccountStatus
{
    [StoredValue("A")] Active,
    [StoredValue("S")] Suspended,
    [StoredValue("C")] Closed
}

[Storage(Name = "accounts", Layout = StorageLayout.Columns)]
public class Account : Entity
{
    [Stored(True = "Y", False = "N", Fallback = "N")]
    public bool Active { get; set; }                  // 'Y' / 'N'; 'y' or any other token reads as false

    [Stored(Format = "yyyyMMdd")]
    public DateOnly Opened { get; set; }              // '20240301' - order-preserving, so ranges push down

    [Stored(Epoch = StoredEpoch.Milliseconds)]
    public DateTimeOffset LastSeen { get; set; }      // 1709251200000

    [Stored(EnumForm = StoredEnumForm.Code)]
    public AccountStatus Status { get; set; }         // 'A' / 'S' / 'C'

    [Stored(Null = "")]
    public string? Nickname { get; set; }             // '' means null

    [Stored(Trim = true)]
    public string BranchCode { get; set; } = "";      // CHAR(10) padding is not part of the value

    [Stored(Zone = "Europe/Paris")]
    public DateTimeOffset OpenedAt { get; set; }      // naive wall time recorded in Paris
}
```

- **Round trip:** each declared property hydrates to its logical value and writes back the raw
  legacy form, so other applications reading the table keep working.
- **Pushdown follows the encoding.** Equality on a bool pair or enum code pushes down; range, order,
  and `Min`/`Max` push down for epochs, numeric enums, order-preserving formats (`yyyyMMdd`,
  `yyyy-MM-dd HH:mm`, but not `dd/MM/yyyy`), and a `Zone` without daylight saving on a timestamp
  column. A `Trim` column supports `StartsWith` only, and a `Null`-sentinel property refuses
  comparisons with null. Anything else is refused before SQL with `filter-unsupported` or
  `aggregate-unsupported`; Koan never loads the table to filter in memory.
- **Zone:** the host must know the `TimeZoneInfo` id (`stored-zone-unknown` otherwise). An
  ambiguous wall time (the repeated autumn hour) reads with the standard offset, and the binding
  records Caveat `zone-ambiguous-hour`.
- **Custom codec:** `[Stored(Codec = typeof(MyCodec))]` names an `IDataMappingCodec` with a public
  parameterless constructor and `LogicalType` equal to the property type; set
  `CodecPreservesOrder = true` only when the stored form sorts like the value.
- **Invalid declarations refuse at bind:** `stored-declaration-invalid` (encodings that exclude each
  other, or one that does not apply to the type), `stored-encoding-family`,
  `stored-fallback-invalid`, `stored-zone-unknown`, and `codec-type-invalid`.

**Decode errors.** A row value the encoding does not recognize (`'Q'` in the `active` column above,
when no `Fallback` is declared) fails the read with `StoredValueException`
(`koan.data.columns.stored-value-unrecognized`). The message names the Entity, the source, the row
key, the property, and the column, and never the value, because `Sylin.Koan.Web` copies the message
into its Problem body, `Sylin.Koan.Mcp` returns it as `execution_error`, and loggers write it. The
value is kept only in `StoredValueException.StoredValue`, truncated to 64 characters with control
characters escaped, for an application `catch`:

```csharp
using Koan.Data.Abstractions; // StoredValueException

try
{
    var accounts = await Account.All(ct);
}
catch (StoredValueException error)
{
    // error.RowKey and error.Column locate the row; error.StoredValue is the only place the value appears.
    Console.Error.WriteLine($"{error.Code}: {error.Entity} row {error.RowKey}, column {error.Column}");
}
```

Correct the row, extend the declaration, or declare `Fallback` (a declared token, `[StoredValue]`
code, or member name) so unrecognized values decode as a known value without a per-row log.

### 5. Combine columns into one property (`[RowConverter<T>]`)

When a property spans several columns (or a value needs logic no single-column encoding covers),
declare a row converter. Its columns and claimed properties are static, so they can never come
from configuration:

```csharp
using Koan.Data.Abstractions;             // EntityRowConverter<T>, IRowConverterColumns
using Koan.Data.Abstractions.Annotations; // [Storage], [RowConverter<T>]
using Koan.Data.Core.Model;               // Entity

[Storage(Name = "people", Layout = StorageLayout.Columns)]
[RowConverter<PersonRow>]
public class Person : Entity
{
    public string FullName { get; set; } = "";        // produced by PersonRow from first_name + last_name
    public string Email { get; set; } = "";           // bound normally -> email
}

public sealed class PersonRow : EntityRowConverter<Person>, IRowConverterColumns
{
    public static IReadOnlyList<string> ReadColumns { get; } = ["first_name", "last_name"];
    public static IReadOnlyList<string> WriteColumns { get; } = ["first_name", "last_name"];
    public static IReadOnlyList<string> ClaimedProperties { get; } = [nameof(Person.FullName)];

    public override void Read(IReadOnlyDictionary<string, object?> row, Person entity) =>
        entity.FullName = $"{row["first_name"]} {row["last_name"]}".Trim();

    public override void Write(Person entity, IDictionary<string, object?> row)
    {
        var space = entity.FullName.IndexOf(' ');
        row["first_name"] = space < 0 ? entity.FullName : entity.FullName[..space];
        row["last_name"] = space < 0 ? null : entity.FullName[(space + 1)..];
    }
}
```

- **Read and write:** `Read` receives exactly the declared read columns (catalog spelling, raw
  driver values, `null` for NULL) after the other properties are set; `Write` must set every
  declared write column and no other, and those values reach the driver untouched by any codec.
  Koan creates one converter per bound plan, so it must be stateless and thread-safe. Unmapped
  columns outside the converter survive `Save`.
- **Queries:** `Person.Query(p => p.Email == email)` pushes down as usual and
  `Select(p => p.FullName)` projects through the converter, but filtering, sorting, or aggregating
  `FullName` is refused before SQL with `koan.data.columns.converter-claimed-query` and no row is
  read. Query a declared column instead.
- **Refusals:** at bind, `converter-type-invalid`, `converter-property-unknown`,
  `converter-column-absent`, `converter-column-claimed` (the column is also bound to a property or
  the key), and `converter-column-computed`; at write, before any row changes,
  `converter-write-incomplete` (a declared column left unset) and `converter-write-undeclared` (an
  undeclared column set).
- **Investigation:** claimed properties report `State = Converted`, and the converter's declared
  columns are treated as claimed, so they are not reported as unmapped.
- **Document layout:** a converter (like `[Stored]`) is inert on a `Document` route; Koan records
  the fact `koan.data.storage.converter` (reason `converter-not-applicable`), and
  `Schema.Investigate` reports Info `converter-not-applicable` (`stored-not-applicable` for
  `[Stored]`).

### 6. Cut over from a legacy SQL table to a Koan Document store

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
  marker table) and activating `Next` durably in `.koan/data/active-route.json`.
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
4. **Encodings and decode errors** — seed raw `'Y'`/`'N'`, `'20240301'`, epoch milliseconds, and
   enum codes, verify each hydrates to its logical value and writes back the raw form, and that
   `Account.Query(a => a.Opened > cutoff)` pushes down; then seed `'Q'` into a bool-pair column
   without `Fallback` and verify `GET /api/accounts/{id}` fails with a Problem that names the row key
   and column while neither the body, the MCP `get` result, nor any log line contains `'Q'`
   (`StoredValueException.StoredValue` does).
5. **Row converter** — verify `first_name`/`last_name` combine into `FullName` on read and split on
   `Save` (raw read-back), and that `Person.Query(p => p.FullName == name)` refuses with
   `koan.data.columns.converter-claimed-query` without reading a row.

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
  bind (`koan.data.columns.naive-timestamp-zone-required`) unless it declares
  `[Stored(Zone = "<TimeZoneInfo id>")]` — otherwise map it as `DateTime` or use a timezone-aware
  column such as `timestamptz`.
- **Managed fields, TTL, lexical search, and analytics refused:** `[Timestamp]`, `[CreatedAt]`,
  `[UpdatedAt]`, `[Ttl]`/`[ExpiresAfter]`, `[Searchable]`, `[Required]` indexes, polymorphic
  families, ambient partitions (unless the Entity declares
  `[Storage(IgnoreAmbientPartition = true)]`, DATA-0187), and `Sylin.Koan.Data.Analytics` composition
  are refused on `StorageLayout.Columns`; `RemoveAll(RemoveStrategy.Fast)` is also refused to protect triggers and
  identity state.
- **Declared encodings and row converters are Columns-only and store-honest:** `[Stored]` and
  `[RowConverter<T>]` are inert on the `Document` layout; a converter-claimed property, a `Trim`
  column compared by equality, a `Null`-sentinel property compared with null, and a range over a
  non-order-preserving format are refused before SQL rather than answered by loading the table.
- **Coverage:** declared encodings, decode errors (including the redaction of stored values from
  HTTP Problems, MCP results, facts, and logs), and the row converter are CoreOnly-proven on SQLite
  and DuckDB. PostgreSQL and SQL Server encodings (`CHAR(1)` boolean pairs, `CHAR(n)` trim, naive
  `timestamp` / `datetime2` with `Zone`) are covered only by the container lanes; Cockroach, MySQL,
  and Firebird are not certified for them.

## Interacts with

**Named sources and cutover.** Configure `Layout`, `ReadOnly`, and `StorageLifecycle` per source in
[named sources](../capabilities/data/named-sources.md), and review maintenance-window requirements in
[store cutover](../capabilities/data/store-cutover.md) and
[default-route cutover](../guides/data/default-route-cutover.md).

**Schema evolution on Document stores.** Once data moves to a `Layout=Document` store, property
renames and TTL work via `[RenamedFrom]` and `[Ttl]` — see
[expire and evolve records](expire-and-evolve-records.md).
