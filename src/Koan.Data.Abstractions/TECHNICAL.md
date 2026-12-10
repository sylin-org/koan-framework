---
uid: reference.modules.Koan.data.abstractions
title: Koan.Data.Abstractions - Technical Reference
description: Provider-facing entity, query, result, and capability contracts.
packages: [Sylin.Koan.Data.Abstractions]
source: src/Koan.Data.Abstractions/
last_updated: 2026-12-02
validation:
  date_last_tested: 2026-07-15
  status: reviewed
  scope: public contract source inventory; runtime behavior remains owned by Data.Core and adapter suites
---

## Contract

- This project defines the boundary shared by Data.Core and data adapters. Application-facing
  `Entity<T>` statics live in `Koan.Data.Core`, not here.
- `IDataRepository<TEntity, TKey>` owns key reads, writes, bulk operations, readiness, and repository
  creation semantics.
- `IQueryRepository<TEntity, TKey>` accepts one structured `QueryDefinition` and returns a
  `RepositoryQueryResult<TEntity>` that carries the receipt Koan checks the store against (filter, window, count).
- Adapters declare optional behavior through typed interfaces and `DataCapabilities`; consumers
  negotiate those facts instead of inferring support from a provider name.

## Key types

- `IEntity<TKey>` — the minimal entity identity contract.
- `IDataRepository<TEntity, TKey>` — provider CRUD, bulk, readiness, and batch boundary.
- `IQueryRepository<TEntity, TKey>` — structured query and count execution.
- `QueryDefinition` — filter AST, sort, projection, page, partition, and optional count strategy.
- `RepositoryQueryResult<TEntity>` and `CountResult` — values plus execution/estimate facts.
- `MutationResult<TEntity,TKey>`, `BatchResult`, and `BatchItemResult` — mutation, commit, atomicity, and ordered
  per-operation facts.
- `DataCapabilities` — typed query, write, isolation, retention, and schema capability binding.
- `DataSourcePlan`, `StorageLifecycle`, `DataSourceAccess`, and `DataOperationEffect` — immutable source ceiling
  and exact dispatch-effect vocabulary. `DataSourcePlan.Layout` and `EntityReadOnly` carry a source's storage
  overlays (DATA-0183).
- `StorageLayout`, `[Storage(Layout, ReadOnly)]`, `[FrameworkEntity]`, `StorageReadOnlyException`, and
  `StoragePolicyCodes` — the storage overlay vocabulary (DATA-0183).
- `SchemaInvestigationReport` and its parts, `SchemaInvestigationCodes`, `DataInstructions.SchemaInvestigate`, and
  `IStoreGeneratedIdentity` — catalog-only schema investigation and store-assigned identity.
- `DataFailure`, `DataFailureContext`, and `IDataFailureClassifier` — stable public failure/outcome contract (a
  `DataFailure` carries the core `AdapterFailureKind` and, when Data distinguishes more, a `DataFailureKind` over it) and
  the adapter-owned native type/code translation seam.
- `IDataNativeEvidenceSink` — write-only restricted native evidence with an opaque bounded public reference.
- `DataClaimSet`, `IDataClaims`, and `DataCapabilityProfiles` — one inert executable claim projection, including
  source-specific profiles derived from `DataSourceIntegrationDescriptor`, with exact deterministic references
  shared by runtime and TestKit.
- `PatchPayload<TKey>` and `PatchOp` — the provider-neutral patch operation accepted by Data.Core.
- `IFieldTransform`, `IFieldTransformContributor`, and `IFieldTransformInspector` — neutral contracts for
  host-compiled round-trip storage transforms and cross-pillar inspection.
- `IDataSourceIntegrationFactory`, `IDataSourceIntegration`, and `IDataSourceInspectorAdapter` — source-only
  activation, registered reads, and neutral inspection without an Entity repository.
- `StorageAddress`, `StorageContainerReference`, and `StorageContainerDescriptor` — provider-neutral addressing,
  opaque source binding, intrinsic traits, and policy-projected operations.
- `DataField`, `DataRecord`, `RecordSet`, and `RecordSetExecution` — ordered neutral shape/value/completion and
  `MaterializedValueV1` accounting.
- `OperationPlan`, `IDataOperationBinding`, and `BoundOperationParameter` — immutable registered-read decisions and
  provider-native payload seam.
- `MappingDescriptor`, `MappingBindingDescriptor`, `MappingIdentityDescriptor`, `MappingPath`, and `PhysicalPath` —
  inert aggregate-to-record meaning shared by every Family.
- `IDataMappingCodec`, `MappedRecord`, and `MappingReceipt` — one physical encoding, missing-preserving values, and
  exact plan-use evidence for hydration, writes, queries, projections, and indexes.

## Mapping vocabulary

- Logical selection and physical location are separate. A logical path never carries a provider expression, and a
  physical path is an ordered root plus neutral structured segments.
- `Canonical` is the sole writable authority. `Derived` describes a provider-maintained or virtual read expression;
  it cannot enter an ordinary write receipt.
- A writable codec must encode and decode. An explicit read-only binding may use a decode-only codec, but it cannot
  qualify filters, ordering, conditional writes, or indexes that require physical parameter encoding.
- `MappingConvention` is an adapter-supplied managed-store default only. An application-declared map wins; external
  shapes never depend on an adapter silently reinterpreting the fluent grammar.

## Storage overlays (DATA-0183)

- `StorageAttribute` stays `Inherited = true` for `Name` and `Namespace`. `Layout` and `ReadOnly` are read with
  `GetCustomAttribute<StorageAttribute>(inherit: false)` by the one resolver, Data.Core's `EffectiveStoragePolicy`, so
  an Entity root derived from an abstract base does not take them from it. A family variant takes its root's policy;
  declaring either on a variant fails at startup (`StoragePolicyCodes.VariantDeclaration`).
- Layout precedence: framework-entity shield, then `DataSourcePlan.Layout`, then `[Storage(Layout)]`, then `Document`.
  Read-only precedence: `DataSourceAccess.ReadOnly` (the ceiling), then the shield, then
  `DataSourcePlan.EntityReadOnly`, then `[Storage(ReadOnly)]`, then writable. Each decision carries a reason from
  `StoragePolicyCodes`.
- `[FrameworkEntity]` is not inherited. A marked Entity ignores the source's `Layout` and `ReadOnly` settings; only its
  own declaration applies.
- `StorageReadOnlyException` derives from `InvalidOperationException`, never `NotSupportedException`, because
  transition dispatch catches the latter. Its message names the Entity, the source, the reason and one correction.
- `DataCapabilities.ColumnsLayout` says the repository binds `StorageLayout.Columns`; an adapter without it stores such
  an Entity as a document. `DataCapabilities.SchemaInvestigation` says the repository answers
  `DataInstructions.SchemaInvestigate` (effect `Read`) without provisioning and without reading rows.
- The investigation report types are `required`/`init` records and enums, never positional, and carry strings rather
  than `Type`. They never hold a row value, a connection string or a server name.
- Every code, reason and caveat is a constant on `StoragePolicyCodes` or `SchemaInvestigationCodes`
  (`Koan.Data.Abstractions.Diagnostics`); the same code is a finding's `Code` and an operation refusal's prefix.
- `IStoreGeneratedIdentity.IdentityIsStoreGenerated` may read the catalog to bind a plan; it never writes and never
  provisions.
- `[Stored(...)]` (with `StoredEpoch`, `StoredEnumForm` and `[StoredValue("...")]` on enum members) declares how a
  column Koan did not write encodes one property. It is read with inheritance, replaces the automatic codec choice of
  the Columns layout, and is inert on the Document layout. The relational binder checks the combination rules and the
  accepted column families when the plan binds; `StoredAttribute.Codec` carries
  `[DynamicallyAccessedMembers(PublicParameterlessConstructor)]` so a trimmed host keeps the custom codec's constructor.
- `[RowConverter<TConverter>]` names an `EntityRowConverter<TEntity>` that also implements `IRowConverterColumns`.
  The column and property lists are static abstract members read through the closed generic attribute, so binding needs
  no `MakeGenericType` and nothing can come from configuration. The non-generic base has a `private protected`
  constructor; both attributes share one `AttributeUsage` and are read with `inherit: false`.
- `StoredValueException` derives from `InvalidOperationException`. Its message names the Entity, the source, the row
  key, the property and the column, never the value; the value is kept only in `StoredValue`, truncated to
  `MaximumValueLength` with control characters escaped in the constructor. `ToString()` is not overridden, and the
  inner exception never carries the value.

## Member access metadata (SEC-0047)

- `MemberFacts` is the one fold of a member's access declarations: its `FieldPolicy` (`[Privileged]`, `[Classified]`
  and its forms, `[ServerOwned]`), whether it is unstored (`[NotMapped]`, `[IgnoreStorage]`), left out of embedding
  text (`IEmbeddingIgnoreAttribute`), or opted back in to an agent input (`IAllowClassifiedAiAttribute`, which Koan.AI's
  `[AllowClassifiedAi]` implements). Strictest wins: privileged when any declaration says so, encrypted at rest when any
  is a `ClassifiedAttribute`, and the most restrictive `WirePolicy` (`Authorized` < `ServerOwned` < `Redact` <
  `WriteOnly`); the category is the nearest classification's.
- `MemberFacts.Of(MemberInfo)` reads `Attribute.GetCustomAttributes(member, inherit: true)`, which walks a property's
  override chain; `MemberInfo.IsDefined` and `PropertyInfo.GetCustomAttributes` do not, so no reader asks them for
  access metadata. `MemberFacts.Of(IEnumerable<Attribute>)` is the pure fold the Entity descriptor applies to its
  generated or reflected declarations. `FieldPolicy.Resolve(member)` is its policy.
- A member that hides (`new`) a public base property of the same name keeps that property's sensitivity:
  `MemberFacts.HiddenDeclarations(member)` walks the base types for it (skipping the override chain, which is the same
  member), and `MemberFacts.Of(declarations, hidden)` folds only the hidden `PrivilegedAttribute` forms and
  `[ServerOwned]`. Whether the new member is stored, embedded or opted in to AI stays its own declaration.
  `MemberFacts.Of(MemberInfo)` applies both; the Entity descriptor receives the hidden declarations from the reflective
  build or the generated registration.
- `[Privileged]`, `[Classified]` and each sugar form (`[Pii]`, `[Phi]`, `[Pci]`, `[Secret]`) are multi-use and declare
  their own `AttributeUsage`, so an override that restates one does not hide what its base declared, for the runtime
  and for the generator alike. Encryption at rest is what a `ClassifiedAttribute` is; `PrivilegedAttribute` has no
  `EncryptAtRest` to override.

## Source Integration and neutral records

- A named source resolves an exact `IDataSourceIntegrationFactory`; source-only use never enters the Entity provider
  catalog or constructs a synthetic repository.
- Inspection references and continuations are opaque and source-bound. Data Core validates capability, source,
  descriptor shape, page bounds, and policy-projected operations before returning them.
- Neutral values form a closed algebra. Provider objects, streams, cursors, arbitrary POCOs, and native document types
  convert before `DataRecord` construction, reject, or remain on an explicit native surface.
- A `RecordSet` fixes its shared field shape before the first row. Ordinal access is lossless; exact-case name access
  requires one field; presence bits preserve missing separately from explicit null.
- DTO projection compiles constructor/record or writable-property ordinal reads once per target type per result.
  Direct ADO queries, registered reads, and inspection samples use this same path without dictionary/JSON conversion.
- Registered operations are `Read + Records/Scalar + Buffered`. Opaque bindings require one frozen, provider-enforced
  read lane. Active segmentation rejects unless an explicit host/control-plane surface exists. Calls are uncached and
  never replayed after dispatch.

## Stored-field transform boundary

- A functional module contributes an `IFieldTransformContributor` through standard DI. Data.Core owns compilation,
  ordering, per-type memoization, clone-before-write, and reverse-on-read placement.
- A contributor returns `null` for Entity types it does not affect. Stable contributor ids and order are diagnostic
  and composition inputs, not application configuration.
- `IFieldTransformInspector` lets another pillar make a safe structural decision without referencing the functional
  module. Cache uses it to exclude transformed Entity types; it does not learn Classification internals.
- These contracts do not authorize adapters to apply, omit, or reorder transforms. Supported application paths enter
  through Data.Core; direct repository use is outside that facade guarantee.

## Projection isolation

- This contract assembly does not reference ASP.NET Core or a JSON Patch library.
- HTTP and agent projections parse their native request formats and normalize them to `PatchPayload<TKey>` before
  calling Data. Adapters therefore implement Data semantics without inheriting protocol machinery.
- `PatchPayload<TKey>` is the one Data patch shape; projection-specific request documents and media types remain with
  their projection owners.

## Query ownership

- Data.Core plans pushdown and residual work. An adapter translates and executes the filter it is
  given; it does not invent a second query planner.
- The read window (order, seek and take) is one axis. A store declares per order, through `IStoreQuery.Window`
  (`WindowSupport`), whether it judges that order and where it places nulls. Data sends the window only for an order
  the store declared; the store applies the order, the seek and the take whole and reports `WindowApplied`. Koan judges
  every window the store declines. No adapter reports a sort or a page on its own.
- An adapter reports filter, window, projection, total, and count execution. Data validates the receipt before
  fallback or public materialization. A false handled flag is a contract failure, not permission for a silent retry.
- Data owns the only correctness order: provider candidates, residual predicate, a declined window's order, true
  total, pagination, projection, then application-visible Lifecycle. Candidate rows discarded by those stages do not emit
  load callbacks.
- `QueryDefinition.CountStrategy == null` means no total was requested. Pagination alone must not
  cause an adapter to add count work.
- `DataCapabilities.BoundedPaging` means the adapter faithfully executes the
  coordinator-supplied pushable candidate filter and applies the requested candidate page before
  application materialization. Each result must report provider-handled pagination and the complete
  total order. It does not promise cursor resumption, snapshot isolation, or mutation-safe iteration.
- There is no public `Pager`, cursor, resume-token, or provider stream primitive in this assembly.
  Data.Core composes its qualified `AllStream`/`QueryStream` facade from numbered provider pages.
- The filter engine (`LinqFilterCompiler`, the in-memory and dictionary evaluators, `JsonFilterParser`,
  `FilterSplitter`, `FieldPathResolver`, `VectorFilterReader`) lives in Koan.Data.Core beside the Entity descriptor,
  in this assembly's `Koan.Data.Abstractions.Filtering` namespace; its rules are in Koan.Data.Core's TECHNICAL.md.

## Entity and batch receipts

- `GetMany` is positional: output cardinality equals input cardinality; identities remain in input order; duplicates
  repeat the same visible result; missing or invisible identities occupy `null` slots.
- Native bulk methods execute once for the prepared set. A mismatched affected count is outcome-unknown and is never
  replayed. Lifecycle preparation completes for the whole set before dispatch; completion callbacks run only after
  an exact successful receipt.
- Exact upsert insert/update distinction (`DataCapabilities.MutationOutcomes`) is served by the store path for every
  store. Ordinary `Save` remains the compact path when the distinction is irrelevant.
- `IBatchSet.IsAtomic` and `IBatchSet.ReportsItemOutcomes` qualify the created execution seam. `BatchResult.Atomicity` and
  `CommitOutcome` report what occurred. Complete item outcomes are returned in logical builder order even when the
  provider groups native adds, updates, and deletes.
- Data's transaction coordinator is deferred sequential coordination, published as `TxCaps.DeferredCoordination`.
  It never advertises local/native atomicity; native transaction capabilities belong to the provider's Direct seam.

## Error and compatibility posture

- Unsupported optional behavior should be reported through capability negotiation or a corrective
  `NotSupportedException`, not silently approximated as a stronger guarantee.
- Data owns provider-neutral failure kind, commit outcome, retry disposition, and replay disposition. Adapters
  classify native exception types/codes through `IDataFailureClassifier`; message-text classification is invalid.
- `Committed` and commit `Unknown` outcomes require replay `Never`. Timeout is distinct from caller cancellation,
  and retryability never implies business-operation replay safety.
- Adding a capability token is not sufficient by itself: the adapter must implement and test the
  advertised behavior.

## References

- [DATA-0107 — provider-bounded Entity streams](https://github.com/sylin-org/koan-framework/blob/main/docs/decisions/DATA-0107-provider-bounded-entity-streams.md)
- [DATA-0096 — unified filter pipeline](https://github.com/sylin-org/koan-framework/blob/main/docs/decisions/DATA-0096-unified-filter-pipeline.md)
- [ARCH-0084 — unified capability model](https://github.com/sylin-org/koan-framework/blob/main/docs/decisions/ARCH-0084-unified-capability-model.md)
- [ARCH-0040 — configuration and constants naming](https://github.com/sylin-org/koan-framework/blob/main/docs/decisions/ARCH-0040-config-and-constants-naming.md)

## Enum storage contract

Default Entity storage preserves enum names as strings, including nullable values, nested values, collections,
and declared EnumMember aliases. Unnamed numeric values fail instead of silently changing the storage format.
Queries use the same spelling. Ordinary enum ordering uses declared ordinal ranks in native expressions while
the stored value stays a string; native ordering of arbitrary Flags combinations rejects correctively.
An explicit external mapping codec remains responsible for its declared physical representation.
Rows or columns that hold numeric enum values are not rewritten automatically; they require an explicit
migration to the string representation.
## Atomic insertion contract

`IInsertOnlyRepository<TEntity,TKey>.Insert` requires native physical identity uniqueness. Success
returns the submitted entity with its assigned key and Inserted/Committed. A proven collision returns
Conflict/NotCommitted with the submitted key and no entity. It never loads or returns the existing row.
Unsupported shape, unrelated constraint errors, cancellation after dispatch, and uncertain commit must
not become collision receipts. `DataCapabilities.InsertOnly` is shape-qualified by the selected repository.
## Counterpart query contract

SameIdInFilter is a logical same-Entity identity relationship. Data replaces it with a
BoundSameIdInFilter containing a scoped predicate and opaque provider target captured under
the guarded target context. ICounterpartQueryRepository binds that target without candidate
reads. FilterSupport.SupportsSameIdIn defaults false, including FilterSupport.Full.
Filter.Snapshot owns operand/path/set collections and clones binary atoms. Ordinary row-only
filters preserve existing opaque provider scalar behavior. Counterpart trees and their isolation
scopes require supported immutable or copied atoms; unsupported opaque values reject before
provider dispatch. DateTime equivalence preserves its binary representation, including kind and
ambiguous local state. ClrFilter remains explicitly opaque and cannot enter a counterpart query. IQueryReadEvidence is operation-local Data
evidence for returned row identities, references, routes, partitions, and scope; it is not
a reusable permission or provider snapshot-isolation receipt.

ReadEvidence metadata is ignored by System.Text.Json and by serializers honoring IgnoreDataMember.
It must not be exposed as application JSON.

## Conditional mutation guards

IConditionalWriteRepository.ConditionalReplace accepts the normalized Filter, not an
Expression. The low-level seam carries no adapter-local lambda capture; low-level callers compile
expressions with LinqFilterCompiler.Compile (Koan.Data.Core) explicitly. Required Entity
ReplaceIf intent has no read-then-save fallback. Strict snapshot, complete native support and row-only
qualification belong to Data admission. Binary atoms are copied; unsupported opaque atoms refuse.

`IConditionalDeleteRepository.ConditionalDelete` and Entity `DeleteIf` apply the same admission
contract to deletion by immutable identity plus stored-row guard. The provider must execute one native
conditional delete; a prior read followed by ordinary identity deletion is explicitly not a fallback.

Document CAS implementations using the CLR evaluator call CompileConditional. That bounded
entrypoint compares exactly: a DateTime matches only the same whole value — ticks, kind and, for a local time,
the side of an ambiguous daylight-saving hour — a DateTimeOffset only the same instant at the same offset, and a
binary value only the same bytes, so a guard never matches a row it did not observe. Managed fields refuse,
because their values live in the persisted record rather than the entity the guard is evaluated over.
The ordinary query evaluator compares a DateTime and a DateTimeOffset by their instant, as queries always
have, and a binary value by its bytes; it is not a conditional-write path. `IMaintenanceScopes` runs background work once per
ambient scope, one per tenant under `Koan.Tenancy` (SEC-0033). A bool cannot describe a postcommit
exception: native acknowledgement failure, cancellation and completion errors propagate.
