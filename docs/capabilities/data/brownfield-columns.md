---
type: REFERENCE
domain: data
title: "Brownfield flat tables and read-only storage"
audience: [ai-agents, developers]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: docs/capabilities/data/brownfield-columns.md - verified against StorageAttribute.cs (including IgnoreAmbientPartition, DATA-0187), RelationalRepositoryBase.cs, StorageLayout.cs, FrameworkEntityAttribute.cs, EffectiveStoragePolicy.cs, EntityStoragePolicies.cs, Data.Schema.cs, EntitySchemaStatics.cs, RelationalColumnsMapping.cs, RelationalRepositoryBase.Schema.cs, StoredAttribute.cs, StoredEpoch.cs, StoredEnumForm.cs, StoredValueAttribute.cs, RowConverterAttribute.cs, RowConverterAttributeOfT.cs, EntityRowConverter.cs, IRowConverterColumns.cs, StoredValueException.cs, SchemaInvestigationCodes.cs, StoragePolicyCodes.cs, RelationalStoredCodecs.cs, and RelationalRowTransform.cs
---

# Brownfield flat tables and read-only storage

Bind an `Entity` directly to an existing relational table without a `Json` column using
`[Storage(Layout = StorageLayout.Columns)]`, enforce `[Storage(ReadOnly = true)]` across every
Koan surface, and inspect catalog bindings with `TEntity.Schema.Investigate(ct)` without reading
any row data. Declare how a legacy column encodes a value with `[Stored(...)]`, and translate
several columns into one property with a `[RowConverter<T>]`.

## You need

| Piece | Package | Note |
|---|---|---|
| `[Storage(Layout, ReadOnly)]`, `StorageLayout`, `TEntity.Schema.Investigate` | `Sylin.Koan.Data.Core` (built-in via `Sylin.Koan` / `Sylin.Koan.App`) | owns `EffectiveStoragePolicy`, read-only chokepoint, and investigation entry points |
| `[Stored(...)]`, `[StoredValue("...")]`, `[RowConverter<T>]`, `EntityRowConverter<TEntity>`, `StoredValueException` | `Sylin.Koan.Data.Abstractions` (referenced by every Data package) | declarations only; the relational Columns binding honours them |
| `[Column]` and `[NotMapped]` | `System.ComponentModel.DataAnnotations.Schema` (BCL) | overrides physical column names or excludes transient properties |
| One relational connector | `Sylin.Koan.Data.Connector.Sqlite`, `DuckDb`, `Postgres`, `Cockroach`, `MySql`, `SqlServer`, or `Firebird` | only relational adapters honour `StorageLayout.Columns`; non-relational adapters store `Document` |
| Read-only Web / OpenAPI / MCP projections (optional) | `Sylin.Koan.Web`, `Sylin.Koan.Web.OpenApi`, `Sylin.Koan.Mcp` | projects `ReadOnly` as HTTP `405`, OpenAPI exclusion, `/_koan/client.mjs`, and hidden MCP tools |

## The constraint box

> **The constraint:** `StorageLayout.Columns` binds tables Koan does not own
> (`RelationalTableOwnership.Foreign`): Koan never creates, alters, indexes, or truncates them.
> Binding resolves catalog metadata once per `(entity, source)` on first use and caches only
> successful plans. Read-only posture is resolved once per `(entity, source)` by
> `EffectiveStoragePolicy` (`Access=ReadOnly` ceiling, then `[FrameworkEntity]` shield, then source
> `Koan:Data:Sources:{s}:ReadOnly`, then `[Storage(ReadOnly = true)]`, then writable) without
> constructing a repository.

## Bind, protect, and investigate

```csharp
using System.ComponentModel.DataAnnotations.Schema;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core;
using Koan.Data.Core.Model;

[Storage(Name = "customers", Layout = StorageLayout.Columns, ReadOnly = true)]
public class Customer : Entity
{
    public string DisplayName { get; set; } = "";            // fold tier -> display_name
    [Column("bal_cents")] public long? Balance { get; set; } // declared tier -> bal_cents
    public DateTime CreatedUtc { get; set; }                 // fold tier -> created_utc
}

// Catalog-only inspection: never reads rows, counts, or issues DDL.
SchemaInvestigationReport report = await Customer.Schema.Investigate(ct);
```

## How binding and policy work

- **Column name resolution:** `[Column("...")]` or property `[StorageName("...")]`, then exact CLR
  name, then case-insensitive match, then snake/Pascal fold, then `[RenamedFrom("...")]`. The
  primary key (`Id` on `Entity` or `Entity<TKey>`) binds the table's single-column primary key.
  A table with a composite primary key is refused with `koan.data.columns.composite-key`; when the
  key property also resolves to a column outside the primary key (single or composite), the report
  adds `koan.data.columns.key-not-primary`, so both problems show at once (DATA-0187).
- **Source overlays:** set `Koan:Data:Sources:{source}:Layout` (`Document` or `Columns`) and
  `Koan:Data:Sources:{source}:ReadOnly` (`true` or `false`) in configuration. Both keys are ignored
  by `[FrameworkEntity]` infrastructure types (`KoanOutboxEntry`, `JobRecord`, and siblings), while
  `Access=ReadOnly` remains the absolute ceiling.
- **Read-only enforcement across surfaces:**
  - **Data pipeline:** throws `StorageReadOnlyException` (`koan.data.storage.read-only-refused`)
    before validation, write-stamps, or identity generation; cascades to read-only children refuse;
    `[Ttl]` purge skips read-only entities.
  - **HTTP / `client.mjs` / OpenAPI:** write routes return `405 Method Not Allowed` with
    `Allow: GET, HEAD`; `Koan-Access` and `/_koan/client.mjs` omit write capabilities; OpenAPI
    excludes write operations.
  - **MCP:** mutation tools are hidden from `tools/list` (including STDIO) and direct calls return
    `read_only`.
- **Diagnostics:** `TEntity.Schema.Investigate(ct)` returns `SchemaInvestigationReport` (with
  `Paradigm`, `Properties`, `Columns`, `Findings`, `ReadsServiceable`, `WritesServiceable`, and
  `SuggestedEntitySource`). The same report powers `GET /_koan/studio/schema?entity=...` in
  Development and the opt-in `koan_schema_investigate` MCP tool (`Koan:Mcp:Operations:Schema=true`,
  grant `@ops:schema`). A `NOT NULL` column with no default that no property binds is reported as
  Info `koan.data.columns.column-unmapped`; the finding adds "inserts are refused" only when the
  Entity is writable, because a read-only Entity never inserts.

## Shared tables inside a tenant partition

A `Columns` Entity binds one existing table, so by default any active partition refuses the operation
with `koan.data.columns.partition-unsupported`. For a shared reference table read from inside
`EntityContext.Partition("tenant-1")`, opt in with `IgnoreAmbientPartition`:

```csharp
[Storage(Name = "countries", Layout = StorageLayout.Columns, ReadOnly = true, IgnoreAmbientPartition = true)]
public class Country : Entity
{
    public string Name { get; set; } = "";
}

using (EntityContext.Partition("tenant-1"))
{
    var germany = await Country.Get("DE", ct);   // reads the shared table instead of refusing
}
```

- The repository cannot tell an inherited partition from one you name, so with the opt-in an explicit
  `Country.Get(id, "tenant-9")` or `InPartition("tenant-9")` also reads the shared table. Leave the flag
  off when a partition request on that Entity should be an error.
- Without the opt-in, clear the partition for one block instead: `using (EntityContext.Partition("")) { ... }`.
- The flag only affects `StorageLayout.Columns` Entities (and explicit maps) on relational connectors.

## Declared encodings (`[Stored(...)]`)

When a legacy column does not hold the value the way Koan's automatic codec expects, declare the
encoding on the property. A declaration replaces the automatic codec for that property and is
checked when the plan binds, before any data SQL:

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
    public bool Active { get; set; }                  // 'Y' / 'N'; any other token reads as false

    [Stored(Format = "yyyyMMdd")]
    public DateOnly Opened { get; set; }              // '20240301'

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

| Declaration | Property type | Column families | What pushes down |
|---|---|---|---|
| `True` + `False` | `bool` | text or untyped; integer when both tokens parse as integers | equality |
| `Format` | `DateTime`, `DateOnly`, `TimeOnly`, `DateTimeOffset` (format must carry `z`, `zz`, `zzz`, or `K`) | text or untyped; integer for a digits-only format on `DateTime` / `DateOnly` | equality; range, order, `Min`/`Max` only when the format is order-preserving (`yyyyMMdd`, `yyyy-MM-dd HH:mm` yes; `dd/MM/yyyy` no) |
| `Epoch = Seconds` / `Milliseconds` | `DateTime` (UTC), `DateTimeOffset` | integer, decimal | equality, range, order, `Min`/`Max` |
| `EnumForm = Name` | enum | text | equality, range, order |
| `EnumForm = Number` | enum | integer, decimal; text | equality, range, order on numeric columns; equality on text |
| `EnumForm = Code` or any `[StoredValue("...")]` member | enum | text, integer | equality |
| `Zone = "<TimeZoneInfo id>"` | `DateTimeOffset` | naive timestamp, untyped | equality; range, order, `Min`/`Max` on a timestamp column only when the zone has no daylight saving |
| `Null = "<token>"` | any built-in form | as the base form | the base form's operators; comparisons with null are refused |
| `Trim = true` | `string`, enum by code or name | text | `StartsWith` only; equality, range, and order are refused (padding differs by store) |
| `Codec = typeof(T)` | `T.LogicalType` | by `T.PhysicalType` (`string` text, integral integer, `bool` boolean, `Guid` uuid, and so on) | equality; range and order only with `CodecPreservesOrder = true` |

A comparison the encoding cannot honour in the store is refused before SQL with
`koan.data.columns.filter-unsupported` or `koan.data.columns.aggregate-unsupported`: Koan never
loads the table to filter in memory on your behalf.

**Combination rules** (refused at bind with `koan.data.columns.stored-declaration-invalid`): one
of the bool pair, `Format`, `Epoch`, an enum form, or `Codec` per property; `True` and `False`
together and on `bool` only; `Zone` on `DateTimeOffset` only; `Null` and `Trim` combine with any
built-in form; `Fallback` only with a bool pair or an enum; `CodecPreservesOrder` only with
`Codec`. Other bind refusals: `stored-encoding-family` (the encoding does not apply to the column's
type), `stored-fallback-invalid` (the fallback is not a declared token, code, or member name),
`stored-zone-unknown` (the host does not know the zone id), and `codec-type-invalid`.

**A custom codec** implements `IDataMappingCodec` with a public parameterless constructor,
`LogicalType` equal to the property type, and both `CanEncode` and `CanDecode`. Koan creates one
instance per bound plan:

```csharp
using System.Globalization;
using Koan.Data.Abstractions;             // IDataMappingCodec
using Koan.Data.Abstractions.Annotations; // [Storage], [Stored]
using Koan.Data.Core.Model;               // Entity

public sealed class CentsTextCodec : IDataMappingCodec
{
    public string Id => "cents-text";
    public Type LogicalType => typeof(decimal);
    public Type PhysicalType => typeof(string);
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical) =>
        logical is decimal amount ? decimal.ToInt64(amount * 100m).ToString(CultureInfo.InvariantCulture) : null;

    public object? Decode(object? physical) =>
        physical is string text ? long.Parse(text, CultureInfo.InvariantCulture) / 100m : null;
}

[Storage(Name = "ledger", Layout = StorageLayout.Columns)]
public class LedgerLine : Entity
{
    [Stored(Codec = typeof(CentsTextCodec))]
    public decimal Amount { get; set; }               // '12345' means 123.45
}
```

On the `Document` layout `[Stored]` is inert; `Schema.Investigate` reports Info
`koan.data.columns.stored-not-applicable`.

## Decode errors and fallbacks

A row value the declared (or automatic) encoding does not recognize fails the read with
`StoredValueException` (an `InvalidOperationException`, code
`koan.data.columns.stored-value-unrecognized`). Its message names the Entity, the source, the row
key, the property, and the column, and **never the value**:

```text
koan.data.columns.stored-value-unrecognized: Account row 42 on source 'Default': column active holds a value the encoding of Account.Active does not recognize (StoredValueException.StoredValue holds it, truncated). Correct the row, extend [Stored(...)] on Active, or declare Fallback.
```

- **Why the value stays out of the message:** `Sylin.Koan.Web` copies an
  `InvalidOperationException` message into the Problem body, `Sylin.Koan.Mcp` returns it as
  `execution_error`, and every logger writes it. Problems, MCP results, facts, and logs therefore
  carry the row key and column but never the stored value, and the inner `MappingValueException`
  has no inner chain that could quote it.
- **Where the value is:** `StoredValueException.StoredValue`, truncated to
  `StoredValueException.MaximumValueLength` (64) characters with control characters escaped, for an
  application `catch` or a debugger. `RowKey`, `Column`, `Property`, `Entity`, `SourceName`, and
  `Code` are properties too.
- **Fallback:** on a bool pair or an enum, `Fallback` names a declared token, `[StoredValue]` code,
  or member name that any unrecognized value decodes as, with nothing logged per row.

```csharp
using Koan.Data.Abstractions; // StoredValueException

Account? account = null;
try
{
    account = await Account.Get(id, ct);
}
catch (StoredValueException error)
{
    // error.Message carries error.RowKey and error.Column; only error.StoredValue holds the value.
    Console.Error.WriteLine($"{error.Code}: {error.Entity} row {error.RowKey}, column {error.Column}");
    string suspect = error.StoredValue; // the application decides whether this value may be shown or logged
}
```

## Row converter (`[RowConverter<T>]`)

When one property spans several columns, or several columns form one property, declare a row
converter. It derives from `EntityRowConverter<TEntity>` and lists its columns and claimed
properties statically through `IRowConverterColumns`, so the declaration can never come from
configuration. Koan copies the lists once when the plan binds:

```csharp
using Koan.Data.Abstractions;             // EntityRowConverter<T>, IRowConverterColumns
using Koan.Data.Abstractions.Annotations; // [Storage], [RowConverter<T>]
using Koan.Data.Core.Model;               // Entity

[Storage(Name = "people", Layout = StorageLayout.Columns)]
[RowConverter<PersonRow>]
public class Person : Entity
{
    public string FullName { get; set; } = "";        // produced by PersonRow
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

- **Contract:** `Read` receives exactly the declared read columns (catalog spelling, raw driver
  values, `null` for NULL) after the unclaimed properties are set. `Write` must set every declared
  write column and no other; the values reach the driver untouched by any codec. The converter is
  created once per bound plan and must be stateless and thread-safe.
- **Binding:** claimed properties get no column binding and report `State = Converted` in
  `Schema.Investigate`. Columns the converter declares count as claimed, so they are not reported
  unmapped, and unmapped columns outside the converter survive `Save`. Bind refusals:
  `converter-type-invalid`, `converter-property-unknown`, `converter-column-absent`,
  `converter-column-claimed` (a column also bound to a property or the key), and
  `converter-column-computed` (a write column the store computes or generates).
- **Queries:** `Select(p => p.FullName)` projects through the converter, but a filter, sort, or
  aggregate over a claimed property is refused before SQL with
  `koan.data.columns.converter-claimed-query`; Koan never loads the table to answer it. Query a
  declared column instead.
- **Writes:** a `Write` that leaves a declared column unset is refused with
  `koan.data.columns.converter-write-incomplete`; one that sets an undeclared column is refused with
  `koan.data.columns.converter-write-undeclared`. Both refuse before any row is written.
- **On the `Document` layout** (or an adapter that does not honour `Columns`) the converter is
  inert: Koan records the fact `koan.data.storage.converter` (reason `converter-not-applicable`) and
  `Schema.Investigate` reports Info `koan.data.columns.converter-not-applicable`.

## Do not, on `StorageLayout.Columns`

- Do not expect DDL creation, migrations, or `RemoveAll(RemoveStrategy.Fast)` — Koan refuses DDL on
  foreign tables and requires row-by-row `RemoveAll()`.
- Do not attach `[Timestamp]`, `[CreatedAt]`, `[UpdatedAt]`, `[Ttl]`/`[ExpiresAfter]`,
  `[Searchable]`, `[Required]` indexes, polymorphic families, ambient partitions (unless the
  Entity declares `IgnoreAmbientPartition = true`), or `Sylin.Koan.Data.Analytics` — all are
  refused on `Columns`.
- Do not expect a nested or dictionary-key filter (`Meta.tier`) to reach SQL on `Columns`: the
  layout declares no nested-path pushdown, so such a predicate is not pushed down.
- Do not map a naive `TIMESTAMP` (no offset) or `Unknown`-family column to `DateTimeOffset` without
  a zone — Koan refuses `koan.data.columns.naive-timestamp-zone-required`; declare
  `[Stored(Zone = "<TimeZoneInfo id>")]`, use `DateTime`, or use a timezone-aware column
  (`timestamptz`).
- Do not filter, sort, or aggregate a property a row converter produces, compare a `Trim` column by
  equality, or compare a `Null`-sentinel property with null — each is refused before SQL rather
  than answered by loading the table.
- Do not expect `[Stored]` or `[RowConverter<T>]` to change a `Document` entity — both are inert
  there and reported as `stored-not-applicable` / `converter-not-applicable`.

## Leaves

- **Full walkthrough and cutover:** [adopt and migrate legacy SQL databases](../../recipes/adopt-and-migrate-legacy-databases.md)
- **Source configuration keys:** [named sources](named-sources.md)
- **Cutover to a Document store:** [store cutover](store-cutover.md) · [default-route cutover guide](../../guides/data/default-route-cutover.md)
