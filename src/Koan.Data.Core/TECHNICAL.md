---
uid: reference.modules.Koan.data.core
title: Koan.Data.Core - Technical Reference
description: Contracts, options, design and operations for the Koan data core.
packages: [Sylin.Koan.Data.Core]
source: src/Koan.Data.Core/
last_updated: 2026-12-02
validation:
  date_last_tested: 2026-07-15
  status: reviewed
  scope: public Data.Core source inventory and current capability contracts; adapter behavior remains suite-owned
---

## Contract

- Inputs/Outputs
  - Core interfaces and helpers for aggregates (IEntity<TKey>, conventions, helpers)
  - Generic facades as second-class helpers: `Data<TEntity, TKey>`
- Options (selected)
  - Paging defaults and limits (via typed Options)
  - Naming and constants policy (see ADR ARCH-0040)
- Error modes
  - Validation and adapter errors surface as exceptions; adapters may wrap provider errors
  - Common host-backed Entity/Data operations use `KoanHostContextException` when no host is active,
    the selected provider is disposed, or a required Data service is absent
- Success criteria
  - Predictable materialized paging plus explicit capability negotiation for provider-bounded streams

## Key types and surfaces

- Primary abstractions: `IEntity<TKey>`, helpers and extensions for data operations
- Extension points: adapter/provider implementations consume these primitives

## Entity descriptor ownership

`EntityDescriptor` is the one static description of an Entity: a dense process-wide `Number`, key, root and
variant types, one member table and the type's attributes (data source, adapter, storage binding, policy, traits).
Each `EntityMember` carries its `PropertyInfo` (as the Entity type reflects it, resolved once), name, CLR type,
JSON name (`[JsonPropertyName]`, else camelCase), getter,
setter (whichever the property declares, of any accessibility, init-only included; none for a get-only one), flags (`Identity`, `Ignored`, `Ttl`, `Classified`, `Searchable`, `Version`,
`ParentReference`, `Privileged`, `Trim`, `Lowercase`, `Uppercase`, `Timestamp`, `TimestampOnSave`), parent edge and `[RenamedFrom]` prior names. Members are the public
non-indexer instance properties, most-derived declaration per name, ordered by name.

- `RegistrySourceGenerator` emits one `EntityDescriptor.Register<TEntity, TKey>(...)` call per Entity at
  `[ModuleInitializer]`. It records the member table and the Entity's key-typed `EntityOperations`, so neither
  is closed at run time. This is the NativeAOT path and reads no reflection.
- The generator declares every concrete Entity it sees. One the member table cannot describe (a custom trait
  attribute, a setter generated code cannot name, a private nested type) is declared with
  `EntityDescriptor.Declare<TEntity, TKey>()` or `Declare(Type)`, whose descriptor is the reflective build; the call
  carries `[RequiresUnreferencedCode]`/`[RequiresDynamicCode]`, and `KOAN0006` still warns where it applies. The two
  paths differ only in how the descriptor is built, never in whether the host knows the type. A spec proves both
  builds produce equal descriptors.
- An Entity no generator declared (a generic Entity closed at run time, such as `EmbedJob<TEntity>`, or an assembly
  loaded after composition) is described on first use by the reflective build.
- The constructor validates: one identity, at most one writable `long`/`int`/`string` version, a
  `SetNull` parent that is writable and nullable, and at most one `[Ttl]` member, writable, persisted, not classified,
  and a `DateTimeOffset` or `DateTime` (nullable or not). `Ttl` is that member and `TtlDefault` its `[ExpiresAfter]`
  duration (the member's, else the type's). A `[Classified]` member must have a setter, of any accessibility (the read
  reverse sets the plaintext back), and a get-only one is refused with that correction; `ClassifiedPropertyBag` reads
  its classified members from the member table. Each member's `Policy` (`FieldPolicy`: `[Privileged]`,
  `[Classified]` and their forms, `[ServerOwned]`) and its access flags (`Privileged`, `Classified`, `ServerOwned`,
  `Ignored`, `EmbeddingIgnored`) are one fold, `MemberFacts.Of(declarations, hidden)` (SEC-0047): strictest wins across
  the member and every property it overrides, plus the sensitivity of any base property of the same name it hides
  (`EntityMember`'s `hiddenDeclarations`, which the reflective build reads with `MemberFacts.HiddenDeclarations` and the
  generated registration emits from the same walk), so the flags and the policy cannot disagree, and a reader of a member that is
  not an Entity's (`FieldPolicy.Resolve`, `MemberFacts.Of(member)`) gets the same answer. Readers here
  (`FieldPathResolver`, `MemberPathResolver`, `ProjectionResolver.IsExcludedFromStorage`, the mapping and structured-value
  plans, `EntityJsonSerialization`) ask it rather than `IsDefined`, which ignores a property's override chain.
- Key, root and variant types are the descriptor's (`EntityRootDescriptor` is gone). The root is the highest concrete
  Entity in the chain (DATA-0109); an abstract type is its own. The reflective build refuses public property names
  that differ only by case and the reserved `__koan_type`; the generator declares such an Entity, so the one refusal
  holds for both.
- Declarations are their own parsers. An attribute marked `IEntityDeclaration` (`[Index]`, `[Unique]`, `[Ttl]`,
  `[StorageName]`, `[ExpiresAfter]`), or derived from a base the Abstractions assembly names with
  `[EntityDeclarationBase]` (`[Column]`, `[DatabaseGenerated]`, `ValidationAttribute`), is passed to the descriptor as
  an instance, per member and for the type. The generator re-emits each application as a construction (constructor
  and named arguments as literals, with `GetCustomAttributes(inherit: true)`'s inheritance and single-use rules) and
  knows no attribute's meaning; the reflective build reads the same applications. An application generated code cannot
  write (an inaccessible attribute, constructor or argument type) sends the Entity to `Declare`. A new
  descriptor-relevant attribute carries the marker and needs no generator change.
- One fold turns the instances into facts, identically for both builds: the `Ttl` flag; `EntityMember.ColumnName`
  (`[Column]`, else `[StorageName]`, else the name, the rule `ProjectionResolver.DeclaredColumnName` owns);
  the storage name (the type's `[StorageName]` over `[Storage]`'s); `TtlDefault`; `Indexes` (the implicit primary key,
  member `[Index]`/`[Unique]` grouped by name or group and ordered by `Order`, the type's `Fields` indexes, and the
  `[Ttl]` member's, merged into a single-member index on it); `Projection` (the persisted scalar and enum members but
  the identity, with column name and non-TTL index coverage); and the validation plan (each member's
  `ValidationAttribute`s, `[Required]` first, skipping a store-generated identity). Index declarations on a classified
  or unpersisted member are refused with the descriptor. Members, indexes and projection follow the member table's
  name order.
- Child edges are a fact about two types and depend on what a host knows, so the descriptor keeps `Parents` only.
  `EntityCatalog.ChildEdges(parentType)` and `HasOnDeletePolicies(parentType)` invert the parents of the host's
  descriptors (variants excluded). An Entity described after composition is admitted on the catalog's next read, and
  the edges are inverted again once, under the catalog's gate. The interceptor pipeline, `RelationshipMetadataService` and relationship
  navigation read the host's catalog; without a host there are none, and navigation says so.
- Readers of member facts take them from the descriptor: the hygiene, timestamp and TTL write stamps, the TTL read
  filter and purge, `EntityLifecycleContext`'s protected members, the mirror's latest-write timestamp, and
  `RelationshipMetadataService`. Hygiene and
  timestamps apply to every member with a setter, private and init-only included.
- `EntityCatalog` is the host's array of descriptors, indexed by `Number`, built once at composition from
  every declared Entity.
- A declaration the constructor refuses does not fail the host: `EntityCatalog.Refused` keeps the error,
  `KoanDataCoreModule.Start` logs one warning naming the Entity and the correction, boot provisioning skips it,
  and the Entity's first use throws the same correction. The other Entities serve.
- Type attributes have one rule each, applied in the constructor for both builds. `Adapter` is `[SourceAdapter]`,
  else `[DataAdapter]`, and a blank name is none; `DataSource` is `[DataSource]` on the type itself, trimmed, and a
  blank name is none. `Policy` (`EntityPolicy`) is what the type declares on itself, never inherited: its own
  `[Storage]` `Layout`, `ReadOnly` and `IgnoreAmbientPartition`, `[FrameworkEntity]`, and the inherited
  `[OptimizeStorage]`. `StorageOptimization` follows from it: a string identity of an `Entity` or under
  `[OptimizeStorage(Guid)]` is stored as a GUID.
- Readers take these from the descriptor and never read the attributes or look a property up again:
  `AdapterResolver`, `RoutedSource`, `EffectiveStoragePolicy`, the variant refusal, storage facts, the boot route
  scope, the relational repository and the document adapters' identity plans.
- One setter rule: `EntityMember.Set` reaches any declared setter. A non-public or init-only one (the identity's or any
  member's) is reached by an `UnsafeAccessor` the generator declares on the setter's own type; the reflective build
  uses the setter as found. A setter declared on a generic or inaccessible type cannot be named, and `KOAN0006` warns
  that the Entity is left to the reflective build. `CanWrite` means "has a setter".

## Entity operations ownership

`EntityOperations` is the dispatch half, the descriptor's sibling: one object per Entity, registered by the same
`EntityDescriptor.Register<TEntity, TKey>` call. `EntityOperations<TEntity>.Current` is its single-generic contract
(`IEntityOperations<TEntity>`) for a caller that names the Entity but not its key. `EntityOperations.For(Type)` is the
key-erased base for a caller that holds only a `Type` (`Accept`, `GetRepositoryUntyped` and the internal untyped
members). The concrete `EntityOperations<TEntity, TKey>` is generated code's one static generic root, so NativeAOT has
native code for a value-type key (ARCH-0150). A type the generator did not see gets the same object by reflection, and
a value-type key without dynamic code is refused with the wiring it needs.

`LegacyAliasReads` owns reads through a `[RenamedFrom]` prior name: the drift and alias facts, and the scope
`TEntity.Schema.Backfill()` opens to find rows to rewrite. The `Lifecycle` builder stays on its existing owner, the
`TEntity.Lifecycle` static extension.

## Patch operation ownership

- Data accepts one provider-neutral `PatchPayload<TKey>` made of `PatchOp` values.
- Web, MCP, and future protocol projections own request documents, media types, and normalization into that shape.
- Data Core owns patch execution, lifecycle, persistence, and result semantics; adapters do not parse HTTP payloads.
- The contract boundary has no ASP.NET Core dependency and no parallel object-shaped patch request path.

### Typed merge/partial applicators (AE-16)

- `MergePatchApplicator`/`PartialJsonApplicator` expose `ApplyToCopy(target)` only: they serialize the target with
  the Entity document serializer, admit and merge the supplied members into that document, and restore it through
  `EntityJsonSerialization` (the same materialization persistence reads with). The input target is never mutated;
  a refused, malformed, or non-convertible patch throws before any state exists to save.
- Admission uses native `System.Text.Json` contract metadata via `KoanJson.CreateAdmissionOptions()`
  (public-setter writable, non-ignored members with the document's wire names,
  `JsonTypeInfoKind.Object`/`Dictionary`/`Enumerable` item shapes) and applies recursively to every
  supplied object, dictionary entry, and array element, including newly created subtrees. Patch admission stays
  distinct from restoration: a private setter the document restores is not permission for a caller to assign it.
- Dictionary keys are exact data: never case-aliased and never defaulted. A merge null removes the
  dictionary entry (RFC 7386 removal is representable per key). Typed members under merge-null take
  an explicit CLR default (non-nullable) or explicit null, so constructor seeds do not resurface.
  `MergePatchNullPolicy.Reject` refuses nulls that target non-nullable members;
  `PartialJsonNullPolicy` keeps SetNull/Ignore/Reject as documented.
- Entity identity (`Id` under any wire alias) and the family discriminator (`__koan_type`) are refused, at any
  family node, by name and by resolved member. A new subtree over an abstract/interface member type refuses:
  the concrete shape comes from stored state, never caller input. `JsonNode`/`JsonElement`/`JsonDocument`/`object`-typed
  members are raw caller data and pass through unchanged.

## Context ownership

- `EntityContext` is the Data facade for source, adapter, partition, cache, and transaction routing.
- Its `ContextState` is one typed value in `Koan.Core.Context.KoanContext`, so nested Data scopes share
  Core's logical-flow restoration without making Data the owner of cross-pillar context.
- Tenancy, access subjects, and other modules use their own business-facing facades over
  `KoanContext`; `EntityContext` exposes no generic slice API.
- Durable context carriage is independently registered through `IKoanContextCarrier` and the
  host-owned `KoanContextCarrierRegistry`. The Data-axis DSL describes Data realization only; it does
  not register context carriers.

## Entity lifecycle ownership

- Entity static and receiver `Insert` forward to `Data<TEntity,TKey>.Insert`. Data validates the
  model/cancellation, selects the existing partition scope before repository resolution and awaits
  the existing `IInsertOnlyRepository` terminal inside that scope. Null inherits, empty selects
  default; source, adapter and isolation continue through the normal facade. There is no second
  capability or receipt interpreter. Single-entity Entity.Upsert (and its Save alias) accepts empty
  for default; the other bulk and conditional-change overloads retain their existing contract.
- The optional insert-only terminal enters the same source guard, operation horizon, write plan,
  managed write scope, and field transforms as Save. It negotiates support before provisioning
  readiness and uses upsert lifecycle with `Prior = null`, without reading a collision. Field transforms
  cannot change the dispatched identity. Only a verified Inserted/Committed receipt runs completion.
- Deferred coordination cannot supply an immediate atomic insertion receipt and rejects. Cache and
  Entity variants forward insertion through the existing semantic boundary. Generated identifiers
  propagate from detached storage payloads without replacing the plaintext application model.
- `MutationResult<TEntity,TKey>` remains authoritative: Inserted/Committed returns the application
  instance/key; proven identity collision is Conflict/NotCommitted with no entity. Native nonidentity
  constraint failures are not conflicts. Invalid/ambiguous receipts and post-commit completion errors
  propagate as failures, without rollback or facade retry. Source policy, lifecycle and provider
  qualification can refuse before native dispatch; BeforeUpsert effects are not transactional.
- Root and inherited variant statics retain root receipt typing; string-key receiver inference
  retains the exact variant receipt. Runtime variants continue through the existing write plan and
  discriminator serialization. No Insert companion methods are generated; existing root identity
  collision semantics apply across variants.
- A variant view's `Delete`, `DeleteMany` and batch `Delete` first read the ids through the root under the
  variant target and delete only members of that variant; another variant's id is not deleted and a batch reports
  it `Missing` (DATA-0130).

- `TEntity.Lifecycle` declares persistence behavior inside `AddKoan(() => ...)` or Koan module
  registration. The builder is static syntax; every plan and handler list belongs to one host.
- The outer `EntityInterceptorPipeline` is the single execution boundary. Provider/module decorators sit
  inside it, so cache hits and generated REST/MCP operations cannot bypass Lifecycle, isolation,
  transforms, or storage guards.
- Registering an equal delegate instance repeatedly is idempotent. Distinct handlers retain FIFO
  order. A plan freezes on first inspection or execution and rejects late mutation correctively.
- `UpsertMany` preflights every before-handler before the first write, applies the same compiled write plan as a
  single save, then dispatches the prepared set through one native bulk call. Completion callbacks run only after
  the exact affected-count receipt succeeds.
- Query candidates cross an internal two-stage boundary: Data completes residual filter, fallback sort, total,
  page, and projection first; load Lifecycle observes only the final application-visible Entity rows.
- Remove Lifecycle is preserved by `Safe` and `Optimized`; explicit `Fast` is a deliberate bypass.
- `IDataDiagnostics.GetLifecyclePlansSnapshot()` and `koan.data.lifecycle.selected` facts expose the
  composed handler inventory without retaining runtime entities or service scopes.

## Aggregate configuration ownership

- One immutable `DataProviderCatalog` per host owns canonical IDs, aliases, direct-reference evidence,
  collision rejection, and memoized priority metadata. A provider factory carries no second `CanHandle`
  identity authority.
- `DataDefaultProviderPlan` compiles the default choice once. Repository construction, aggregate metadata,
  vector role correlation, diagnostics, startup facts, and the resolved lock consume that same provider ID
  or receipt; they do not independently rank DI registrations.
- Context/source/Entity/default precedence remains Data-owned. A named choice is required and fails closed;
  only record-to-vector correlation is preferred and may continue through Vector's own automatic policy.
- `DataSourceRegistry` compiles the elected adapter, typed `StorageLifecycle`, typed `Access`, a redacted
  connection identity, adapter settings, and route identity into one immutable host-owned `DataSourcePlan`.
  Runtime arguments may narrow that plan but cannot elevate it; the ordinary default is `Managed + ReadWrite`.
  The plan is minted once per (source, adapter), at start, and its connection identity is the store the provider
  resolves (`IAdapterFactory.ResolveStoreIdentity`), so gates, cutover, drift detection and Direct key on one
  physical identity; a route record saved under the older declared identity is rewritten once on load (DATA-0147).
- `EntityInterceptorPipeline` applies the plan's typed operation-effect gate before cancellation observation,
  segmentation/guard callbacks, readiness, Entity lifecycle, or provider dispatch. A constrained source never
  enters the provisioning-ready seam, which serves `Managed + ReadWrite` alone.
- Known build provenance admits directly referenced connectors plus the deliberate JSON floor. A transitive
  factory cannot become persistence accidentally. Low-level hosts without a generated manifest use a
  deterministic priority fallback explicitly reported as `unknown-provenance-priority`.

- An Entity's configuration is its compiled `EntityDescriptor` plus a route resolved per call by the host's
  `DataSourceRegistry`. There is no separate configuration cache: the per-host repository cache (a bounded LRU)
  lives in the host's `IDataService`. Sequential or simultaneous hosts using the same closed Entity type do not
  share adapter factories, guards, read contributors, configurations, or repositories, and nothing needs a reset
  between hosts.
- `IDataDiagnostics.GetEntityConfigsSnapshot()` is host-owned and contains only configurations observed by that
  host. A configuration is observed when the host builds the Entity's repository; there is no describe-only
  configuration fact, and a route whose repository fails to build records none.
- `IDataDiagnostics.GetAdapterParticipationsSnapshot()` is a separate host-owned execution fact. Merely
  describing an Entity or its route does not activate an adapter; successful repository construction or
  a Direct connection request records the canonical provider and logical source idempotently.

## Data-adapter health participation

- The node graph and its initialization pipeline ship in `Sylin.Koan.Core` under `Koan.Core.Nodes`
  (data connectors become nodes in the data family rebuild). Data Core adds source semantics: provider option binding,
  default paging, and `DataSourceNodes`, a node per source route with a child node per target (table, container,
  database). A child's run validates the target's declared shape, or, on a managed read-write source, provisions it and
  then validates it; every caller that arrives while it runs shares it. A source holds up to
  `DataRuntimeOptions.ReadinessCacheEntries` (4,096) children, least recently used first, so a hot table stays proven
  and an evicted one is proven again on its next use (DATA-0162); a hit costs one short lock in the child memo. A
  target that could not be proven runs again on its next use and throws what its step threw; a rolled-back change
  forgets the target. While a target cannot serve, its source's node shows as degraded.
- `AdapterOptionsConfigurator<TOptions>` lives in `Koan.Core.Adapters`; AI and other
  concerns do not implement a Data paging contract.
- `AdapterBootReporting` lives in `Koan.Data.Adapters.Reporting` and reports Data settings through
  Core provenance. Endpoint resolution delegates to Core's `ServiceDiscoveryReporting` chokepoint.

- `DataAdapterHealthContributorBase` distinguishes connector availability from application
  dependency. A provider participates when it wins default election or is selected by a runtime
  repository or Direct request in that host. A configured named source describes an available route;
  it remains non-gating until an operation actually selects it.
- An available but inactive provider returns `Unknown`, remains non-critical, and must not open a
  connection or mutate backing infrastructure.
- An active provider probes every participating source and is critical. Provider implementations
  retain ownership of the physical probe. A probe must be non-creating; provisioning is a separate
  `Managed + ReadWrite` action and is never inferred from a business-operation failure.
- Selection uses `AdapterResolver`, `DataSourceRegistry`, and `IDataDiagnostics`; connector health
  implementations must not introduce a parallel configuration hierarchy or fallback election.

## Direct physical routing

- Source- and adapter-routed Direct sessions ask the selected provider factory to resolve the
  physical connection, so normal provider configuration and autonomous discovery remain provider-owned.
- `WithConnectionString(...)` is the explicit escape hatch: its value is used literally and never
  reinterpreted as a source or replaced by a configured default. Blank values and `auto` reject before
  provider I/O; use source or adapter routing when Koan should resolve intent.
- A literal connection override retains the named/default source ceiling. Query and scalar carry proven `Read`;
  opaque execute and transaction creation carry `Unknown` and therefore reject on every constrained source.
  Data never infers safety from a SQL prefix or result shape.
- A Direct session refuses, like segmentation, while a Shared-mode isolation axis value is bound (a row-scoped,
  ambient-stamped managed field). It is untyped, so per-entity read predicates (soft delete, Web row filters) are
  not evaluated for it; those paths are covered on the Entity surface (DATA-0129).
- A Direct query returns `DirectRows<T>`: at most the session's `MaxRows` (`Koan:Data:Direct:MaxRows`, 10,000 by
  default), with a `Completion` of `RecordLimit` when the command had more, so a cut answer always says so. The
  untyped, typed, transaction and entity-routed queries obey the same rule and read at most one row past `MaxRows`:
  the entity-routed one asks its adapter for that many through the `relational.sql.maxRows` instruction option
  (`InstructionSql.Query(sql, effect, parameters, maxRows)`), and every relational adapter stops reading there.
  `BoundedReads` decides what happens to the rest: a declared Read outside a caller's transaction cancels its command
  at the bound, on the untyped, typed and entity-routed paths, so Npgsql and SqlClient do not drain the rest of the
  result, and a failure the abandoned rest raises does not fail the read. A command with any other effect, and every
  read in a `DirectTransaction`, is never cancelled: it drains to its end, so a write it carries completes, and a
  failure there is raised. The effect is the caller's declaration, and Koan does not check it against the SQL.
  PostgreSQL enforces a declared Read only on the entity-routed query, which it runs in a read-only transaction, so a
  write labelled Read fails there. On the untyped and typed Direct reads, and on every SQL Server path (SQL Server has
  no read-only statement), a write labelled Read is cancelled at the bound like any read, and the server rolls back
  the statement the cancel interrupts. (DATA-0162).

## Source Integration ownership

- `Data.Source(name)` resolves one immutable host-owned handle for an explicitly configured source and a matching
  `IDataSourceIntegrationFactory`. This catalog is separate from Entity repositories and has no automatic provider
  fallback for named external sources.
- `Describe()` and `Explain(operation)` are pure projections of the same frozen source, mapping, operation, descriptor,
  and claim plans used by execution. They never construct a provider integration or perform I/O.
- `Doctor(ct)` activates only a descriptor that explicitly supports Doctor, applies a Framework timeout distinct from
  caller cancellation, and accepts only documented non-mutating checks. Source integrations activate lazily and are
  disposed with their owning host.
- `Inspect()` applies the source read gate, capability checks, source/reference validation, bounded pages, signed
  host-scoped continuation envelopes, descriptor-shape validation, and access-policy projection before native work
  escapes.
- Registered `Query`/`Scalar<T>` plans are declared during `AddKoan(koan => ...)`, reject duplicate source/operation
  declarations, and freeze binding kind, parameter types, lane name, bounds, timeout, effect, result, and delivery.
- Runtime validation resolves the lane against the immutable source plan once per handle operation. An opaque binding
  requires `EnforcesReadLane`; an effective-read provider binding may execute without one. Active segmentation rejects
  because this application surface has no host/control-plane override.
- `RecordSetMaterializer` owns the one buffered pass, `MaterializedValueV1` accounting, first-limit completion,
  cancellation, provider partial truth, and reader disposal. Inspection samples, registered reads, and typed Direct
  ADO queries converge here.
- DTO projection is result-lifetime bounded and compiled by ordinal. The warm row path performs no member discovery,
  dictionary creation, JSON serialization, or provider-type conversion.
- `Koan.Data.SourceIntegration` activities contain only source, stable operation, provider, effect, result kind,
  attempts, duration, and result count. Parameter values and native payload text are excluded.
- Runtime facts, health, source diagnostics, TestKit applicability, and certification packets consume the exact
  deterministic references emitted by the adapter's inert `DataClaimSet`. The selected source's pure descriptor
  contributes its registered-read, record-result, and inspection profiles once; no diagnostic surface re-infers them.

## Mapping compilation ownership

- `DataSourceBuilder.Map<TEntity>` records one source/entity declaration in the active Koan composition. Duplicate
  declarations reject before host construction.
- `IDataMappingPlans` is host-owned and bounded by `Koan:Data:Mapping:PlanEntries`. It compiles reflection, conflict,
  constructor, member-access, structured-value, identity, codec, and index decisions once, then returns the same
  immutable `MappingPlan` on the warm path.
- Repositories, polymorphic views and source plans are memoized per host in Core's `BoundedMemo`, bounded by
  `DataRuntimeOptions` (`Koan:Data:Runtime`) `RepositoryEntries`, `VariantRepositoryEntries` and
  `SourcePlanEntries`. Concurrent first use creates once; a failed creation is not kept; beyond the bound the least
  recently used entry is evicted and created again on its next use, so a repository whose binding has moved on
  (NK-170) ages out instead of holding a place.
- Whole-object bindings compile read-only virtual sub-bindings for logical leaves. The root remains the sole write
  authority; filters/projections/indexes resolve exact structured physical paths without a second resolver.
- `MappingPlan.Use` warm-reuses one binding/use receipt per logical path and consumer. `Write`, `WriteIdentity`,
  `Hydrate`, selective `Read`, filter/order/patch/conditional/index use all reference those same bindings.
- `MappingConvention` supplies an explicit managed-store Id+Object default when no application map exists. Explicit
  source maps always win.
- Recursive object graphs reject with a correction; relationships and units of work do not leak into aggregate
  mapping. Mark relationship properties out of storage or map an intentional value subtree through a codec.

## Search ownership (`[Searchable]`, `Data.Search`, and `EntityScope<T>`)

- `EntityDescriptor.Search` folds the Entity's `[Searchable]` declarations (`Weight`, `CaseSensitive`, `Language`) once, with the descriptor, in declaration order. Without an explicit attribute it falls back to the text members for portable filter search (an `[Embedding]` Entity drops `[EmbeddingIgnore]` members). `PortableSearchFields` is the fallback field list, and `Lexical` is the `LexicalSpec` an explicit `[Searchable]` declares for relational FTS DDL.
- `Entity.Search(...)`, `Entity.SearchScored(...)`, and `EntityScope<T>.Search(...)` / `.SearchScored(...)` (`Entity.Where(...).Search(...)`) route through `Data<TEntity, TKey>.SearchScored` across three progressive tiers (DATA-0174 / DATA-0175) and record the active tier in `koan.data.search.mode`:
  1. `hybrid` — via `IEntityHybridSearchProvider` (when `Sylin.Koan.Data.AI` is active for the Entity);
  2. `native-fts` — via `ILexicalSearchRepository<TEntity, TKey>` (`DataCapabilities.Lexical`, pushing `FilterSplitter`-eligible predicates to SQLite FTS5 / PostgreSQL `tsvector` and applying residual filters before returning hits);
  3. `portable-filter` — across all queryable stores via `FilterOperator.Contains` without blocking writes on connectors without native FTS.
- Managed read scopes (tenancy, soft delete, access filters) and explicit `EntityScope<T>` filters AND-compose before ranking/returning hits.

## Facet count ownership (DATA-0186)

- `FacetQueryExecutor` (internal) is the single owner behind `Data<TEntity, TKey>.FacetCounts` and the Entity static
  `TEntity.FacetCounts`. Both feed it the ordinary materialized query path (`All(QueryDefinition)`), so partition,
  managed read scopes, residual completion, and field transforms apply as for any query.
- Classification per group: a dimension `ActiveFilter` wins and its `activeSelections` entry is ignored. A selection
  on a `FieldPath` dimension without dot rollups and without a leading `!` lowers to `Eq` (scalar) or `Has`
  (collection). Every other selection is a selector selection.
- No selector selection: one leave-one-out `Filter` per group, deduplicated with `Filter.Equivalent`, one query per
  distinct filter, one bitset per result set. Any selector selection: one query under `baseFilter`. Pushable
  constraints become extra group masks through `InMemoryFilterEvaluator`, and the bitset counts everything.
- No path is store-native counting. Rows are materialized without `absoluteMaxRecords`, so a large set is loaded in
  full, several times on the pushed-down path. Bitsets cost `ceil(rows/64) * 8` bytes per distinct token.
  `ByteFootprint` counts only those arrays.
- Result keys differ by path. The pushed-down path omits a value with no rows in its leave-one-out set; the bitset
  path reports `0` for any value seen in the base set.
- `BitsetFacetIndex<TItem>` is immutable after `Build` and allocates its masks per `Evaluate`, so concurrent
  evaluation is safe. It keeps the caller's `items` reference and shares token arrays with its builder, so neither
  may be mutated after `Build`.
- Not yet covered: facet receipts in runtime facts, HTTP/MCP projection, a record bound, and a native `GROUP BY` /
  `$facet` lowering.

## Mutation and import ownership (DATA-0185)

- `Mutate` and `MutateOrInsert` share one shape. In a deferred scope the change is queued (`Mutate` returns `null`).
  Outside any transaction, on a route that can hold, they open their own hold and read, apply, write, and commit in
  it. Otherwise they run a bounded loop (16 attempts for `Mutate`, 32 for `MutateOrInsert`, one inside an existing
  hold) that retries only `Refusal` conflicts with the `concurrency` word on `[Version]` Entities, plus insert
  conflicts for `MutateOrInsert`.
- `EntityMutator<TEntity>.Apply` reports whether any operation changed the row; `false` skips the write.
  `SetIfDifferent` compares with `EqualityComparer<TValue>.Default`, and `When` applies its nested mutator only when
  the predicate matches the loaded row.
- `Import` is `Repo.UpsertMany` under `TransferFidelityScope.Enter(exact: true)`. The exact fidelity scope, not the
  verb, is what bypasses Lifecycle validation, write stamps, and `[Version]` advance/CAS. Inside a deferred
  `EntityContext.Transaction`, `Import` queues ordinary tracked saves and the exact scope is not re-entered at
  commit, so do not rely on exact fidelity there.
- `EntityContext.SubPartition(segment)` validates with `PartitionNameValidator` and composes with `.`.

## Configuration

- Prefer typed Options for tunables; avoid magic values
- Centralize constants per project (see ARCH-0040)
- Structured query planning follows DATA-0096; bounded Entity streaming follows DATA-0107

## Storage policy ownership (DATA-0183)

`EffectiveStoragePolicy` (`Storage/EffectiveStoragePolicy.cs`) is the one resolution of an Entity's layout and
read-only posture on one source. `Resolve(Type, DataSourcePlan?)` is pure: it reads the descriptor's `Policy` (the
type's own `[Storage(Layout, ReadOnly)]` and `[FrameworkEntity]`), and the plan's `Access`, `Layout` and
`EntityReadOnly`, and is not memoized because every caller is already cached.

| Order | Layout | Reason | Read-only | Reason |
|---|---|---|---|---|
| 1 | framework Entity with a source `Layout`: its own declaration | `layout-framework-shielded` | source `Access=ReadOnly`: read-only | `read-only-source-access` |
| 2 | source `Layout` | `layout-columns-source` / `layout-document-source` | framework Entity with a source `ReadOnly`: its own declaration | `read-only-framework-shielded` |
| 3 | `[Storage(Layout = Columns)]` | `layout-columns-entity` | source `ReadOnly` | `read-only-source-setting` / `writable-source-setting` |
| 4 | Document | `layout-default-document` | `[Storage(ReadOnly = true)]` | `read-only-entity` |
| 5 | | | writable | `writable-default` |

- **Source keys.** `DataSourceRegistry.DiscoverFromConfiguration` reads `Koan:Data:Sources:{s}:Layout` (`Document`,
  `Columns`, case-insensitive) and `Koan:Data:Sources:{s}:ReadOnly` (`true`, `false`) into
  `SourceDefinition.Layout`/`ReadOnly`, and `CompilePlan` copies them to `DataSourcePlan.Layout`/`EntityReadOnly`.
  Both are framework keys, so neither reaches `DataSourcePlan.Settings`. Any other value fails boot naming the key.
- **Outward reads.** `EntityStoragePolicies.For(Type)` resolves the Entity family's root, then the route decision
  `AdapterResolver.ResolveDecisionForEntity` makes under the ambient `EntityContext`, and applies `Resolve` to its
  plan. It constructs no repository, so it never activates a route or adds a source to readiness. A variant answers
  with its root's policy; a variant declaring its own `Layout` or `ReadOnly` is refused there and at startup
  (`KoanDataCoreModule.Start`). `Data<TEntity, TKey>.StoragePolicy` is the same call.
- **Enforcement.** `DataService.CreateRepository` resolves the policy from the same decision, records the facts below,
  and hands it to `EntityInterceptorPipeline`. The pipeline refuses a write with `StorageReadOnlyException` right after
  the source ceiling in `GuardCore`, `IDataOperationGate.Demand` and `IDataOperationGate.Preflight`, so a refused
  write assigns no id, stamps no field and applies no transform; deferred writes refuse at the call. Every delete
  member starts with `DemandDeleteAdmissible`: the source ceiling, the Entity's own read-only refusal, then every
  read-only Entity a Cascade or SetNull edge reaches, before the on-delete horizon is entered. TTL purge skips a
  read-only Entity. `Access=ReadOnly` keeps refusing first through `DataSourcePolicyException`.
- **Facts.** `koan.data.storage.layout` and `koan.data.storage.read-only` (Election; subject `storage:{Entity}@{source}`)
  record non-default decisions only; nothing is recorded for the default policy or for `read-only-source-access`. A
  Columns layout on an adapter without `DataCapabilities.ColumnsLayout` records `layout-columns-not-applicable` and
  logs one Information line; the adapter stores the Entity as a document.
- **Store-generated identity.** The pipeline asks the raw repository's `IStoreGeneratedIdentity` once per route,
  before the first write, and validation then skips the Id rules for a key the store generates.
- **Startup.** With the outbox active on a held-transaction adapter, `KoanDataCoreModule.Start` refuses an
  `Access=ReadOnly` outbox source (`koan.data.storage.outbox-read-only`) before provisioning runs.
- **Investigation.** `Entity.Schema.Investigate()` and `Data<TEntity, TKey>.InvestigateSchema()` send
  `data.schema.investigate` to a repository that declares `DataCapabilities.SchemaInvestigation`; the pipeline lets it past
  the scope guard and runs no readiness for it. Any other adapter answers with `SchemaInvestigationFallback`, which
  reads nothing. `EntitySchemaInvestigation` serves callers that hold a name or a `Type`.
- `ProjectionResolver.TryExplicitColumnName` answers a property's declared column name (`[Column]`, then property
  `[StorageName]`) without the CLR-name fallback of `ColumnNameOf`. Both apply `DeclaredColumnName`, the rule an Entity
  member's `ColumnName` folds, to a bare property a store reaches outside the member table. A reader holding a member
  reads `ColumnName`; Classification's associated data does (through `ClassifiedFieldDescriptor.ColumnName`).

## Filter engine

The filter engine lives here beside the descriptor, in the `Koan.Data.Abstractions.Filtering` namespace; Abstractions
keeps the `Filter` nodes and their non-generic construction.

- `FieldPathResolver` is the one field-binding owner. A segment on an Entity is its member (the table holds no two
  names that differ only by case); only a nested type that is not an Entity is reflected. The resolution of a path on
  an Entity is memoized on its descriptor (`EntityDescriptor.Paths`, 256 paths, least recently used first out; a
  failure is not kept). It records the path's classified, write-only and unpersisted members once, which filtering,
  projection and aggregation, and the filter splitter read; an Entity segment reads its value through the member
  table's getter.
- `MemberPathResolver` (sorting) resolves through the same chain and adds its refusals: a dictionary key, a classified
  member, an unpersisted one. `EnsureSortable` and the projection analyzer ask `EntityDescriptor.MemberOf` for a
  reflected member of an Entity.

- `Filter.SameIdIn<TEntity>(predicate, partition)` is a C# 14 static extension member on `Filter`
  (`FilterExpressions`): it compiles the expression with `LinqFilterCompiler` and builds the node through
  `Filter.SameIdIn(Type, Filter, partition)`. A caller imports `Koan.Data.Abstractions.Filtering`.
- `LinqFilterCompiler` lowers `string.CompareOrdinal(x.F, c) op 0`, `string.Compare(x.F, c, StringComparison.Ordinal) op 0`,
  and `x.F.CompareTo(c) op 0` (either operand order, literal `0` only) to the same `Gt`/`Gte`/`Lt`/`Lte`
  `FieldFilter` as `x.F op c`. Other comparisons stay `ClrFilter`.
- `InMemoryFilterEvaluator` and `DictionaryFilterEvaluator` compare two strings ordinally (`string.CompareOrdinal`)
  for range operators, so an in-memory adapter, a residual, and SQLite's binary range answer the same rows. Relational
  and document translators emit plain comparisons under the store's collation; ordinal agreement there is not part
  of this contract (DATA-0186).

## Query and mutation receipt ownership

- The read plan (`ReadPlan`) owns the final semantic order. `QueryReceiptValidator` rejects false or impossible
  filter, sort, pagination, projection, total, and count facts before Lifecycle or public return.
- Sparse Entity projection is the final Data-owned query stage and uses bounded, compiled member plans. Nested sparse
  object projection rejects correctively; neutral `RecordSet` projection is the intended complex-shape surface.
- `GetMany` normalizes one ordered nullable slot per requested identity and rejects unrequested identities.
- Exact mutation outcomes require `DataCapabilities.MutationOutcomes` plus the native outcome seam. A returned receipt
  must carry the same key, a valid outcome, and a committed result.
- A batch is one-shot. Atomicity is prequalified through both the adapter capability and the created native batch;
  successful results must report committed execution and matching realized atomicity. Complete item results are
  validated in native positions, then remapped to logical builder order.
- A batch delete is scoped like `Delete` (DATA-0124). Under a managed or read scope only the queued ids the scope can
  read are dispatched (one scoped query, or the remove Lifecycle's scoped read); the rest report `Missing` and are
  never sent to the identity-only native delete. Each queued delete records its native slot, so complete outcomes stay
  in builder order. With complete outcomes, `AfterRemove` runs only for deletes reported `Applied`. Without them, a
  store that deleted fewer rows than were dispatched cannot say which removes completed, so the batch throws
  `BatchReceiptRejectedException` and no `AfterRemove` runs, as `DeleteMany` does (NK-302).
- A keyed delete under a scope carries the folded read scope to the store when the adapter declares
  `Write.ConditionalDelete` (DATA-0156): `ConditionalDelete(id, scope)`, `ConditionalDeleteMany(ids, scope)`, and
  `IConditionalBatchDelete.DeleteIf(id, scope)` inside a native batch, which then needs no visibility read. A row that
  leaves the scope after any check is not removed. Other adapters, and scopes holding a counterpart predicate, keep the
  check-then-delete; `IAxisScopeDiagnostics.ScopedDeletesAtStore` reports which path an entity takes.
- A `Get` or `Remove` of many ids under a read scope reads the scope as `In(ids) AND scope`, in slices of the store's
  declared `FilterSupport.MaximumSetMembers` when it declares one, so the scope never turns a working key set into one
  past the store's parameter limit (DATA-0162). A store that binds a set as one value declares no bound and reads the
  set in one statement.
- `ConditionalDelete` (and `Data<T,K>.DeleteIf`) under an active read scope ANDs that scope into the caller's
  guard instead of refusing (DATA-0157). A scope holding a counterpart predicate still refuses.
- A transfer resolves each endpoint, under its applied context, to a `TransferPlace`: elected provider, the factory's
  `ResolveStoreIdentity` for the routed source (or the plan's connection identity when the adapter declares none) and
  the provider's `ResolveStorage` container. Places with one provider and one container name, compared without case,
  and an equal or unknown store are one place: Move and Mirror throw before the lease is taken, Copy returns a zero
  result with a warning (DATA-0125). Identities that differ are not proof of two stores: a `Move` between two stores of
  one provider also needs `ProveDistinctStores` to return true, or it throws before the lease (DATA-0143). Before
  that, both endpoints are asked for their store markers (`ReadStoreMarker`, created where DDL is allowed): the same
  marker is one store, so only a different container in it is distinct; different markers are two stores; without a
  marker on both sides the adapter's proof decides. Cutover's physical-distinctness check asks the same question
  (`StoreMarkers.Compare`) and refuses a target that reads the active default's marker (DATA-0148).
- Transfer journals hold identities only. A bidirectional mirror whose destination wins journals the winning ids and
  re-reads those rows from the destination when it replays them into the source, so the source receives the row the
  destination's adapter materializes (runtime family type, defaults, non-public setters, dictionary keys) and never a
  JSON round trip of the entity. A winner deleted from the destination in between is skipped.
- Bulk reads (`Data<T,K>.BulkRead`: transfers) stream only when the provider advertises bounded paging
  and the key is a proven stream tie-breaker (string, Guid, int, long). An Entity with any other key on a bounded
  provider takes the materialized read with the reason in the `koan.data.stream.execution` fact and the transfer's
  warning, instead of the stream's unsupported-sort rejection (DATA-0113, NK-016). The stream reads in identity order
  and continues after the last identity it returned (DATA-0151), so another writer cannot make a transfer skip or
  re-read a row that was in the source for the whole read. Transfer counters are `long`.
- A Move journals each copied row's id with a SHA-256 fingerprint of its canonical document, taken as read and before
  write preparation stamps it. After the whole source is copied it re-reads each journaled group from the origin and
  deletes only rows whose fingerprint is unchanged. A row changed by another writer stays in the origin and is a
  `Conflicts` entry (the first `Batch` of them) plus a warning; a row already gone is a warning and is not counted in
  `DeletedCount`. A present, unchanged row that fails to delete is still a `BulkMutationReceiptRejectedException`.
  The re-read and the delete are two steps, so a write between them is not detected. The re-read runs no Load
  lifecycle by default; under `TransferFidelity.Semantic` a Load hook that is not deterministic makes every row look
  changed, which keeps rows rather than losing them.
- `MirrorConflict.Latest` compares the Entity's one `[Timestamp(OnSave = true)]` property, or its only `[Timestamp]`
  when it has no OnSave one. A set-once creation stamp, which copies share, never decides. Several deciding
  candidates are ambiguous: a warning names them and every overlap is reported as a conflict.
- Mirror Push and Pull delete every replica row the authoritative side no longer selects. Without a predicate that is
  a row absent there; with one, a row that is absent or no longer matches, judged by the store's own answer to
  `predicate AND Id in (page ids)`, so a replica row whose authoritative counterpart left the predicate converges.
- Transfers are exact by default (DATA-0149): every read and write is still an ordinary facade call, which keeps
  tenancy, source policy, guards, field transforms and receipts in force, but `Run` raises `TransferFidelityScope`
  after admission, so the facade runs no Load, Upsert or Remove lifecycle and `StorageWritePlan` applies the identity
  stamp only. Stored values, OnSave timestamps included, arrive unchanged; the audit callback runs outside the scope.
  `.Fidelity(TransferFidelity.Semantic)` restores Save semantics for one transfer. Cutover keeps its own execution
  owner (DATA-0111).
- The shared transaction coordinator is deferred coordination. On one route whose provider implements
  `IAtomicCommitProvider` and declares `write.atomicCommit`, its commit is one native transaction and a failure reports
  `NotCommitted` with zero completed operations; elsewhere it is sequential dispatch whose failure reports completed
  operation count, commit outcome, retry disposition, and replay disposition without claiming native atomicity. A
  scope opened with `TransactionGuarantee.Atomic` refuses, at tracking time, any operation that cannot join the native
  transaction (DATA-0158). A failure before the first operation is dispatched reports `NotCommitted`, a store's
  `NotSupportedException` included: resolving routes and entering their horizon on either path, provisioning stores and
  beginning the native transaction on the atomic path. The sequential path provisions inside the first operation's
  dispatch, so a provisioning failure there, like any failure of the native commit itself or of sequential dispatch,
  reports `Unknown` (DATA-0161). Only the scope's own refusal of `TransactionGuarantee.Atomic` escapes as
  `NotSupportedException`.
- `EntityContext.Hold` (DATA-0166) is the same native boundary begun at the start of the scope. The coordinator resolves
  the route from the ambient context, or takes the entity's own from `Data<T, TKey>.Hold` (the repository's
  `IRoutedRepository.RouteBinding`, a variant's being its root's), refuses one whose provider is not an `IHeldTransactionProvider`, counts the hold as
  an active mutation of the route (`DataOperationHorizon.AdmitHold`, so a maintenance window waits for it), and tracks
  nothing: `ContextState.Deferring` is null, so Data's verbs go to the repository, and the facade's guard admits each
  operation (`AdmitToHold`): a write must land on the held route, and once the hold has ended early a read refuses too. A
  timer ends a hold past `TransactionOptions.HoldLimit` from a flow of its own. `TransactionHold` enters the ambient context
  as the await completes, the pattern `GuardedOperationAwaitable` uses, so a hold that could not begin leaves nothing in
  the caller's flow. Work that must follow the data registers with `ITransactionCoordinator.AfterCommit` and runs outside
  the scope, on its route; the Entity cache retires its entries that way and reads past itself inside a hold, so no flow sees
  uncommitted rows through it.
- `Send` (DATA-0167) is one async method around `EntityContext.Hold`, in the sender's flow, with no service behind it: the store's turn is the line, and the hold's own
  refusals are what a send that cannot run is told. `TransactionCoordinator.Take` tallies a hold's `Sequence` numbers, which roll back with it by being read from the store at first use, through `Data<T,K>.Top`, which takes
  no tiebreaker so that the store can answer out of the column's unique index. `EndedByItsOwner` refuses `Commit` and `Rollback` while `Run` runs. The turn passes on
  as soon as the native commit lands; once the hold has ended, `RaiseHeads` raises the host's `SequenceHeads` to the last number the tally holds for each sequence
  it took on the default store (DATA-0169), a compare-and-swap maximum that completes the head's wake; `AfterCommit` runs after that, before `Send` answers. `Take`
  records a sequence it numbered under a source, an adapter, a partition, a name particle or an equality field, and that sequence is not raised. `SequenceHeads`
  is one singleton per host, registered beside the factory, which hands it and the host's `TimeProvider` (or `TimeProvider.System`) to every coordinator;
  `Send(clock, ct)` replaces the hold's clock as it sets `EndedByItsOwner`, and `EntityContext.Clock` answers a held coordinator's clock, or the host's.
  `WaitPast` takes the head's wake before it reads the head, and at its bound reads `Highest` outside any hold and raises the head to it. Nothing else reads the
  store for a head after its first ask, so a head nobody waits on learns of no other process's commit.
- Deferred entity operations restore their captured source, adapter and partition exactly during
  route resolution and execution. A captured default clears the commit caller's corresponding routing axis.
  Executing a tracked operation suppresses the transaction to prevent recursive enlistment.

## Synchronous console-host ownership

- `IServiceCollection.StartKoan()` is the short synchronous facade over the standard .NET Generic
  Host. It composes Koan when needed, starts every hosted capability, and returns a provider facade
  without blocking for shutdown.
- The returned provider is caller-owned and implements `IDisposable` and `IAsyncDisposable`.
  Disposing it releases its process-default `AppHost` lease before owned services are torn down.
- If discovery or startup throws, `StartKoan()` releases the host lease and disposes the provider
  before rethrowing. A failed start does not leave a selectable ambient host.
- Overlapping providers are safe at the binding boundary: disposing an older provider cannot clear a
  newer owner. Use `AppHost.PushScope(provider)` when concurrent flows must select different providers.
- `StartKoan()` supplies the same `IHostEnvironment`, `IHostApplicationLifetime`, configuration,
  validation, and `IHostedService` lifecycle as other Generic Host applications. Web apps and workers
  use their native builders with `AddKoan()` rather than nesting a second host.

## Usage guidance

- In application models, expose first-class statics:
  - `Item.All(ct)`, `Item.Query(...)`, `Item.FirstPage(...)`, `Item.Page(...)`, `Item.QueryStream(...)`
- Reserve `Data<TEntity, TKey>` for cases where no first-class static exists
- Establish the runtime with a Koan generic host or `StartKoan()` before calling static Entity/Data
  operations; use the typed host-context failure to diagnose lifecycle versus composition errors
- For large sets, prefer explicit pages or a capability-qualified stream; avoid unbounded `All()`

## Explicit numbered paging

- `FirstPage(size)` and `Page(pageNumber, pageSize)` return one materialized page.
- Iterate page numbers until a returned page contains fewer than `pageSize` items.
- Supply an explicit stable sort when repeated or concurrent writes could otherwise change page
  membership, or continue the list from a key instead (below).
- Numbered paging limits the result returned to the caller. Some adapters may still perform
  in-memory fallback work; Koan does not yet promise universally bounded provider execution.

## Keyset pages

- `Keyset<TEntity>` (`Querying/Keyset.cs`) is a declared order plus the Entity identity, which breaks ties in the direction of the
  last member named. It is built once (`By(order => ...)` or `By("-Member")`), refusing a member that holds many values or is an
  object, and an identity outside the provider-stable `string`, `Guid`, `int`, `long`.
- `Data<TEntity, TKey>.Page(order, after, size, query?)` is a `Keyset` read of the executor (card `RW4`, DATA-0170 amended
  2026-12-09): `size + 1` rows after `after` in the keyset's total order, the seek `k <= v AND (k < v OR rest)` per member and
  the identity last. When the store judges the comparison it receives the seek, the order and a batch; a filter it cannot
  apply is Koan's residual, and the page continues by seek after the last candidate until it fills or the store's batch
  comes back short. When the store does not judge the comparison, Koan judges it over the candidates. Either way the page
  is served. Only `order.Required()` refuses a page Koan would judge (or read whole), with `NotSupportedException`, before
  any row is handed out. The extra row decides `Next`; nothing is counted; rows are loaded only once they are kept.
- `KeysetKey` carries the members' values; `Keyset.Write` and `Read` give its text form, typed by the members through
  `System.Text.Json`, so it reads back exactly. Koan.Web's `SealedCursor` seals that text for the wire (DATA-0170).

## Streaming semantics

`AllStream` and `QueryStream` are `Stream` reads of the one read executor (`Pipeline/Reads/ReadExecutor`, card `RW4`), which
runs the compiled `ReadPlan` for every Entity read: list, numbered page, keyset page, top, count, aggregate fallback and
stream. A stream never asks for a total. `batchSize` bounds the candidates Koan reads per store call where the store takes
a batch; it does not describe opaque driver buffers. Consumer pace controls later reads; cancellation and early disposal
stop them.

- **The store judges** the comparison when its declared `WindowSupport` judges the order and the order continues by seek:
  any scalar order over a stable identity (`string`, `Guid`, `int` or `long`). A member that can hold null continues by the
  placement the store declares (`NullPlacement.Low` or `High`): the seek key carries a null-segment flag and continues within
  or past the null block. Each batch receives the filter the store can apply, the seek after the last *candidate*, the order
  and the batch take; Koan finishes the rest of the filter and the stream ends on the store's short batch (READ-WINDOW rule 2).
  Each batch is checked by `QueryReceiptValidator`: a store that ignored the seek or the order, or returned more than the
  batch, is refused.
- **Koan judges** the comparison when the store does not judge the order (it cannot compare, does not order, or does not
  page), or declares no null placement (`Undeclared`) for an order a seek can cross a nullable member in: one read of the
  candidates, carrying only the filter the store can apply, and Koan applies the seek, the order, the filter and the batch
  (READ-WINDOW rule 1), nulls low. Only an order with a collection or aggregate term has no value a seek continues from; it
  is read once in the store's order, and the `read-window` fact gives the reason.
- **Variants** (R86): a variant Entity's read is its root's read, the variant's membership and filter applied by Koan.
- **Refusals** are for invalid input or a store that misreports what it did, each a `QueryStreamRejectedException` with
  a `Rejected` read-plan fact: a batch size below 1 (`invalid-stream-batch-size`); a receipt the validator rejects
  (`provider-stream-receipt-invalid`); more rows than the batch the store took (`provider-stream-page-limit-exceeded`);
  a whole-object sort key nothing can order (`provider-stream-sort-not-handled`). Nothing is refused because a store
  lacks a mechanism.
- **The fact** is the read plan's: `koan.data.read.plan` on subject `read:{Entity}:stream:{order}`, reason
  `store-judged` or `koan-judged`, recorded once per read shape and again only if the answer changes.
- **Ordering.** One total-order stage (`TotalOrder`, register `R76`) makes every windowed order total for a page, a
  keyset and a stream alike: the members named up to the identity, then the identity as the tie-break **in the
  direction of the last member named**, ascending when none is named (`-LastActivityAt` becomes `-LastActivityAt, -Id`;
  ruling of card `RW3`). The identity is matched by name, so a caller's `OrderBy(Id)` is the identity order, and
  members after it are dropped. A sort key that `TypeClassification.IsPortableStreamSortScalar` admits (an enum,
  `bool`, `byte`, `sbyte`, `short`, `ushort`, `int`, `long`, `decimal`, `double`, `DateTimeOffset`, `DateOnly`,
  `TimeOnly`, `TimeSpan`) compares identically on every store. Any other key still streams, in the order of whichever
  side judged it; the read plan's one fact per read says which side that was (register `R82`). A business member named `id` does not replace the identifier; models
  declaring both `Id` and `id` are outside the portable contract.
- **The read plan** (`Pipeline/Reads/ReadPlan`, card `RW3`). One immutable plan per host shape and read shape, compiled
  from the store's declaration (`StoreReadDeclaration`: query engine, filter language, window) and the read
  (`ReadShape`: verb, order, caller filter, pinned and movable scope, transformed members, examination cap). It places
  each filter class (pinned to the store or refused, movable split, Koan-only after reverse), names one judge for the
  comparison, the take kind and the continuation (seek, widen or none), the Koan stages in their fixed order, and one
  fact (`koan.data.read.plan`, subject `read:{Entity}:{verb}:{order}`). The read executor runs it (card `RW4`).
- Open register rows touching streams: `R79` (sorted streams read once).

## Edge cases and limits

- Large result sets need explicit paging or a stream; a stream is bounded per batch only where the store seeks,
  orders and pages (the `store-judged` read-plan fact)
- Concurrency and batches → follow transactional batch semantics (see DATA-0007)
- Adapter capabilities vary. `DataCapabilities.FilterSupport` describes operator semantics;
  `DataCapabilities.FilterExecution` carries `FilterExecutionProfile` (`Native`, `InMemory`, `Scan`, or
  `Unknown`). Do not infer backend pushdown from `DataCapabilities.Linq` or `FilterSupport.Full`.

## Relationship negotiation

- `RelationshipGraphLoader` is the single scalar/set/stream graph-loading owner. It consumes
  `EntityCardinality`, preserves source order and multiplicity, batches parent keys through `GetMany`,
  and sends each child edge to `IRelationshipQueryExecutor` once per bounded source batch.
- `IRelationshipQueryExecutor` remains the child-edge execution owner used by Entity, graph, Web,
  and MCP paths. A batch of roots becomes one `Filter.In` query per edge.
- An edge is one read through the Entity verb (`Data<TChild>.QueryWithoutCount`): the read executor places the filter,
  judges the comparison and loads the rows, and the read plan's one fact (`koan.data.read.plan`) says where it was
  judged. The executor holds no execution-kind taxonomy and no split of its own. Parent keys are coerced to the
  foreign-key type here, for every key shape.
- `RelationshipQueryPolicy.Strict` sets no bound. `RelationshipQueryPolicy.Bounded(maxCandidates, maxResults)` is the
  caller's examination cap (the candidate limit, else the result limit): a read that crosses it is refused before
  it returns partial data, as `fallback-candidate-limit` or `relationship-result-limit`.
- `RelationshipQueryRejectedException` carries safe relationship/provider/reason/correction fields.
  A refusal is recorded as `koan.data.relationship.execution` in the shared runtime-fact snapshot.
- This contract covers direct edges. Recursive graph planning, depth budgets, cross-key-type edges,
  index verification, and fleet-wide performance certification are not included.

## Stored-field transform compilation

- `StorageFieldTransformPlan` is one host-owned singleton. It snapshots DI contributors in stable order, rejects
  duplicate ids, and memoizes one immutable plan per Entity type.
- The write chokepoint shallow-clones the Entity once, then applies applicable transforms in order before repository
  I/O. Materialization applies transforms in reverse order before any supported Entity result leaves the facade.
- Data Core knows only the contracts in Data Abstractions. Classification is one consumer; future round-trip concerns
  must use the same seam rather than add process-static registries or adapter-specific hooks.
- `IFieldTransformInspector` exposes applicability and contributor ids for cache safety and Data-axis explanation. It
  does not expose transformed values or module-specific state.

## Observability and security

- Integrate with platform logging/tracing; propagate operation context
- Data exposure is adapter-specific; enforce auth/permission at the Web or service layer

## Design and composition

- Data.Core provides shared building blocks used by relational/document/vector adapters
- Composes with Web controllers via application models exposing first-class statics

## Deployment and topology

- No standalone runtime; shipped as a library used by apps and adapters

## Performance guidance

- Prefer Entity streams for consumer-paced large-set work on a qualified adapter; use explicit
  materialization or numbered pages when the selected adapter does not provide bounded streaming
- Batch operations according to adapter guarantees

## Compatibility and migrations

- Target frameworks: net10.0
- Adapter compatibility is capability-specific. Use the adapter matrix and runtime facts instead of
  treating package presence as proof of every Data.Core feature.

## References

- ADR ARCH-0040 - config and constants naming: `/docs/decisions/ARCH-0040-config-and-constants-naming.md`
- ADR DATA-0096 - unified filter pipeline: `/docs/decisions/DATA-0096-unified-filter-pipeline.md`
- ADR DATA-0107 - provider-bounded Entity streams: `/docs/decisions/DATA-0107-provider-bounded-entity-streams.md`
- ADR ARCH-0084 - unified capability model: `/docs/decisions/ARCH-0084-unified-capability-model.md`
- Engineering guardrails: `/docs/engineering/README.md`

## Enum storage contract

Default Entity storage preserves enum names as strings, including nullable values, nested values, collections,
and declared EnumMember aliases. Unnamed numeric values fail instead of silently changing the storage format.
Queries use the same spelling. Ordinary enum ordering uses declared ordinal ranks in native expressions while
the stored value stays a string; native ordering of arbitrary Flags combinations rejects correctively.
An explicit external mapping codec remains responsible for its declared physical representation.
Rows or columns that hold numeric enum values are not rewritten automatically; they require an explicit
migration to the string representation.

Entity JSON hydration replaces constructor-seeded members with stored collections. Additive domain collections
with public parameterless constructors and Add(T) round-trip as arrays; a nonempty constructor also needs public
Clear() so hydration cannot duplicate its defaults. Unsupported shapes fail with a corrective error.
The additive array converter is owned by `Koan.Core.Json` (`KoanAdditiveCollectionConverterFactory`) and
reused by typed transport binding. Data retains the separate private-setter and family-discriminator overrides
via `EntityJsonSerialization`.
## Counterpart query execution

EntityInterceptorPipeline binds QueryDefinition.Partition before read scope and dispatch. For counterpart
queries it captures segmentation and legacy managed equality values once per operand, compares
isolation and route bindings, folds target read contributors, and captures the provider target
inside that target context. Target contexts end before native outer dispatch. Native execution
and reverse-order lease disposal remain inside the same async binding lifetime; operation leases
are not reactivated across async contexts. Nested counterparts and complete-filter residuals reject.

The existing facade IQueryRepository.Query entry uses the shared planner and receipt finalizer,
including no-count keyed reads. Data's raw candidate boundary avoids duplicate planning. Native
counterpart receipts carry execution-local evidence. Load lifecycle, relationship materialization,
and streams verify returned row references/identities and Data scope before release. Evidence does
not establish a shared count/page snapshot or permission for rows added by later Web hooks.

## Conditional replacement

Entity ReplaceIf lowers its lambda synchronously, enters the requested partition, resolves the
existing conditional repository and awaits it through completion. EntityInterceptorPipeline strictly snapshots
the Filter before its first await and requires a complete native row guard and conditional capability.
It rejects default/unstable keys, variants, classified/managed guard fields, residual/CLR/counterpart
nodes, active managed/read scopes and deferred coordination. Source policy/operation leases still apply.
Provider-specific mapping/value qualification may occur after advisory BeforeUpsert, before mutation.

The captured key and route must survive lifecycle and write preparation. One native dispatch returns
false for missing/conflict and true for an acknowledged match, including an identical replacement.
Only true invokes AfterUpsert. Before/Prior is advisory, not the atomic preimage. Exceptions after
native dispatch are preserved and can represent an unknown or confirmed commit; there is no retry,
rollback promise or conversion to false. Mutable in-flight caller models are not a concurrency API.
EntityVariantRepository masks conditional support until exact native membership is qualified.
