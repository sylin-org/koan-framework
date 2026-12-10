# Sylin.Koan.Data.Abstractions

Provider-neutral contracts shared by Koan's Entity runtime, data connectors, and modules that need to negotiate data
behavior without activating a provider or host.

Applications normally receive this package through `Sylin.Koan` or `Sylin.Koan.App`. Reference it directly when
implementing a repository/adapter, declaring data capabilities, or consuming the contracts without Data Core.

## Install

```powershell
dotnet add package Sylin.Koan.Data.Abstractions
```

## Meaningful use

An adapter's `IDataStoreFactory` creates an `IDataStore<TEntity,TKey>`; the store declares each further capability
by implementing its interface (`IStoreQuery<TEntity,TKey>`, `IBulkWrite<TEntity,TKey>`, and so on). It declares only
behavior it proves. The Data pipeline binds those declarations once per route and reports them through the shared
capability model:

```csharp
var capabilities = DataCapabilities.For(repository, repository.GetType().Name);
var canStreamByPages = capabilities.BoundedPaging;
```

`QueryDefinition` carries the structured candidate filter, sort, projection, page, partition, and count intent.
`RepositoryQueryResult<TEntity>` carries the rows and the receipt Koan checks the store against (filter, window, count). Consumers negotiate those facts;
they do not infer guarantees from an adapter name.

Receipts are executable truth. A result reports handled filter, sort, page, projection, and count work separately;
`CountResult.Execution` distinguishes exact, optimized-exact, and fast/estimate execution. Data rejects an impossible
or incomplete receipt and never replays a dispatched query or mutation to repair one.

Entity mutation contracts follow the same rule:

- `MutationResult<TEntity,TKey>` reports insert, update, delete, missing, or conflict plus commit outcome.
- `BatchResult` reports realized atomicity and, when the created native batch earns
  `CompleteItemOutcomes`, one outcome per builder call in logical call order. `IBatchSet.Delete(id)` matches on
  identity alone, so Data dispatches only ids visible in the caller's scope; a delete it withholds reports `Missing`
  (DATA-0124).
- `IAdapterFactory.ResolveStoreIdentity(services, source)` names the physical store a source opens, as a one-way
  identity. Two sources reaching one database file, server database and schema, or directory return the same value;
  Data uses it to refuse a transfer onto its own container (DATA-0125). `null` falls back to the source plan.
- `IAdapterFactory.ProveDistinctStores(services, source, other, ct)` answers whether two sources whose identities
  differ are proven to be different stores, from the stores themselves and without writing. A `Move` runs between two
  stores of one provider only when this returns true (DATA-0143); the default is false.
- `IAdapterFactory.ReadStoreMarker(services, source, create, ct)` reads the store marker: one random id in the
  reserved `StoreMarker.Name` (`__koan_store`) table, collection, key or file of the namespace the source addresses,
  created only under the source's DDL consent. Two endpoints are one store exactly when they read the same id; Move and
  cutover ask it before `ProveDistinctStores` (DATA-0148). The marker is never listed as a container. `null` (the
  default) means no marker is readable.
- `RequireAtomic` rejects before deferred loads, Lifecycle callbacks, or provider dispatch unless both the adapter
  claim and the created native execution seam prove atomicity.
- `GetMany` returns exactly one slot per requested identity, preserving order and duplicates and using `null` for
  missing or invisible records.

Adapters also consume one provider-neutral source and failure vocabulary:

- `DataSourcePlan` carries the immutable `StorageLifecycle`, `DataSourceAccess`, route identity, and redacted
  connection identity compiled by Data Core.
- `DataOperationEffect` proves whether dispatch is a read, data write, storage/admin action, or unknown.
- `IDataFailureClassifier` translates native exception types/codes into a `DataFailure`: the core
  `AdapterFailureKind` (`Koan.Core.Failures`), the `DataFailureKind` Data adds over it (`UniqueConflict` over
  `Conflict`, `CrossScope` over `Forbidden`), `DataCommitOutcome`, retry disposition, and replay disposition. Message text is never a classifier. `IDataNativeEvidenceSink` records
  restricted native type/code evidence and returns only an opaque bounded reference to public channels.
- `IAdapterFactory.DescribeClaims` declares adapter capabilities and non-source profiles. For
  `IDataSourceIntegrationFactory`, the pure `DescribeSource(source)` descriptor automatically contributes the
  registered-read, record-result, and granular inspection profiles it supports. The resulting `DataClaimSet`
  supplies the exact references used by execution diagnostics and conformance tooling.

Source-only adapters implement `IDataSourceIntegrationFactory`; they do not manufacture an Entity repository.
`IDataSourceInspectorAdapter` supplies bounded, source-bound container inspection, while `IDataSourceIntegration`
executes immutable registered read plans. Both return the same neutral record contracts:

- `RecordSet` preserves field order, duplicate names, missing versus null, nested neutral values, completion, and
  deterministic byte accounting.
- `INeutralRecordReader` converts one provider result channel incrementally; another channel rejects instead of being
  discarded.
- `OperationPlan` keeps effect, result kind, delivery, binding, read lane, parameters, timeout, and bounds independent.
- `IDataSourceNativeInspector` is the only marker admitted by the explicit native-inspection probe; the raw common
  adapter is not exposed as a policy bypass.

Aggregate mapping uses the same provider-neutral posture. `MappingDescriptor` contains one `StorageAddress`, complete
single/composite identity, logical `MappingPath` values, physical `PhysicalPath` locations, value shape, direction,
generation, authority, and optional `IDataMappingCodec`. `MappedRecord` preserves missing versus present-null values,
and `MappingReceipt` identifies the exact compiled plan/bindings used. These contracts contain no SQL column, BSON,
JSON-column, table, or provider SDK type.

The package also owns the canonical provider-neutral `PatchPayload<TKey>` operation. HTTP JSON Patch, Merge Patch,
MCP, or another projection must normalize its protocol into that operation before entering Data.

Storage overlays (DATA-0183) are declared on `[Storage]`:

```csharp
[Storage(Name = "customers", Layout = StorageLayout.Columns)]   // bind an existing table, one column per property
public class Customer : Entity { public string DisplayName { get; set; } = ""; }

[Storage(Name = "countries", ReadOnly = true)]                   // Koan refuses every write of this Entity
public class Country : Entity { public string Name { get; set; } = ""; }
```

- `StorageLayout` is `Document` (Koan's identity plus one document, the default) or `Columns`. Only relational
  adapters that declare `DataCapabilities.ColumnsLayout` honour `Columns`.
- `Layout` and `ReadOnly` are read from the Entity's own `[Storage]`, never inherited from a base class. A family
  variant takes its root's policy and may not declare either.
- A source may override both through `Koan:Data:Sources:{name}:Layout` and `Koan:Data:Sources:{name}:ReadOnly`, carried
  on `DataSourcePlan.Layout` and `DataSourcePlan.EntityReadOnly`. `Access=ReadOnly` is a ceiling nothing loosens.
- `[FrameworkEntity]` marks infrastructure a Koan package owns; source overrides do not apply to it.
- A refused write raises `StorageReadOnlyException` (an `InvalidOperationException`) with code
  `StoragePolicyCodes.ReadOnlyRefused`, before any write.
- `DataInstructions.SchemaInvestigate` asks a repository declaring `DataCapabilities.SchemaInvestigation` for a
  `SchemaInvestigationReport` built from catalog metadata only: no row, no DDL, no readiness.
- `IStoreGeneratedIdentity` lets a repository say that its store assigns the identity.
- `[Stored(...)]` declares how a legacy column encodes a property: a `True`/`False` token pair, a date `Format`, an
  `Epoch`, an enum form or `[StoredValue("...")]` codes, a `Null` token, `Trim`, a wall-time `Zone`, a `Fallback`, or a
  custom `Codec`. The Columns layout honours it; the Document layout ignores it.
- `[RowConverter<TConverter>]` lets an `EntityRowConverter<TEntity>` produce properties from several columns, with its
  columns declared statically through `IRowConverterColumns`.
- A row value the encoding does not recognize raises `StoredValueException`, whose message names the row key and the
  column but never the value; the value is available only on `StoredValue`, truncated.

The `[ReadOnly]` attribute was removed; declare `[Storage(ReadOnly = true)]` instead.

## Boundaries and failures

- This package is inert vocabulary. It does not register Data Core, elect a provider, open storage, create schemas,
  or expose `Entity<T>` statics.
- It has no ASP.NET Core dependency. Media types, JSON Patch documents, controllers, and HTTP errors belong to Web.
- `ProviderBoundedPaging` promises bounded candidate pages and a complete order, not cursor resumption, snapshot
  isolation, or mutation-safe traversal.
- A provider capability is insufficient without its matching native seam and execution receipt. Stronger behavior
  rejects before work when either half is absent.
- Unsupported optional behavior must reject or negotiate honestly; adapters must not approximate a stronger
  guarantee silently.
- A capability token is a claim, not proof. Provider conformance tests must exercise every advertised behavior.
- Native exception evidence remains adapter-owned and restricted. Data owns the stable public failure kind,
  commit outcome, retry disposition, replay disposition, and safe corrective facts.
- A member's access metadata is one fold, `MemberFacts` (SEC-0047): every `[Privileged]`, `[Classified]` form,
  `[ServerOwned]`, `[NotMapped]`/`[IgnoreStorage]`, `[EmbeddingIgnore]` and `[AllowClassifiedAi]` on the property and on
  each property it overrides counts, strictest wins. An override never loosens what its base declared, and a member that
  hides (`new`) a sensitive base member of the same name keeps that member's sensitivity.

See [TECHNICAL.md](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Data.Abstractions/TECHNICAL.md)
for query ownership, capability semantics, and adapter compatibility rules.

## Atomic insertion contract

`IInsertOnlyRepository<TEntity,TKey>` is an optional native write guarantee, bound on
`DataCapabilities.InsertOnly`. It inserts an absent physical identity and never replaces an existing row.
Reuse `MutationResult` for Inserted/Committed or Conflict/NotCommitted with no existing entity.
Ordinary `Upsert` and `UpsertWithOutcome` remain upserts.
Unsupported identity shapes fail before persistence; ambiguous native outcomes remain failures.

## Enum storage contract

Default Entity storage preserves enum names as strings, including nullable values, nested values, collections,
and declared EnumMember aliases. Unnamed numeric values fail instead of silently changing the storage format.
Queries use the same spelling. Ordinary enum ordering uses declared ordinal ranks in native expressions while
the stored value stays a string; native ordering of arbitrary Flags combinations rejects correctively.
An explicit external mapping codec remains responsible for its declared physical representation.
Rows or columns that hold numeric enum values are not rewritten automatically; they require an explicit
migration to the string representation.
### Dictionary (metabag) paths

A filter path can continue into a string-keyed dictionary member (`IDictionary<string, T>`,
`IReadOnlyDictionary<string, T>`, `IDictionary`, `JsonObject`, `JsonElement`, `DataObject`, or a type
with a `string` indexer). Keys after the first CLR member match case-sensitively (DATA-0187):

```csharp
var gold = Filter.PathEq("Meta.tier", "gold");
var small = Filter.Path("Specs.vram", FilterOperator.Lte, 16.0);
var same = LinqFilterCompiler.Compile<GpuNode>(n => n.Meta["tier"] == "gold");
```

`Filter.Path` splits on `.`, so a key that itself contains `.` is reachable only through a LINQ indexer.
`ResolvedField.DynamicSegments` marks which segments are keys, and `InMemoryFilterEvaluator` is the
reference behavior. A connector pushes such a path only when its `FilterSupport.NestedPaths` is true.

### Same-identity counterpart predicates

`Filter.SameIdIn<TEntity>(predicate, partition)` requires a matching same-ID Entity in that
partition. Null inherits and empty selects the default partition. `QueryDefinition` carries
the predicate; only a connector declaring native counterpart support may execute it. The
complete predicate must be native, including both operands' Data scopes. No CLR fallback,
mutable filter constants, or counterpart mutation guarantee is implied.
