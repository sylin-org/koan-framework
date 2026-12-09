# Sylin.Koan.Data.Cutover technical contract

## Responsibility

The package owns planning, bounded copy, canonical verification, and activation for one graduated default-route
transition. SQLite, MongoDB, and PostgreSQL form the first proven provider set. It consumes three host-owned Data Core
parts and adds one leaf operation package:

- `DefaultDataRouteAuthority` owns durable active-route truth, per-route content generations, and quarantine state.
- `DataOperationHorizon` owns mutation admission and draining around complete semantic operations.
- `DataApplicationManifest` owns the exhaustive discovered Entity-root inventory and eligibility blockers.
- `DefaultRouteTransitionService` owns the migration protocol and public receipts.

Physical `DataSourcePlan` objects and the source/provider registries remain immutable. Cutover changes one operational
pointer; it does not rewrite configuration or adapter selection.

## Planning envelope

Each `Plan()` recomputes the active and target plans, provider capability, physical identities, storage status, complete
container inventories, root storage mappings, bounded-traversal support, and manifest blockers. Inspection is
non-creating. A missing managed SQLite file or reachable empty MongoDB/PostgreSQL database is eligible; an unavailable,
corrupt, locked, nonempty, aliased, read-only, external, or same-connection target is not. An incomplete provider-limited
container inventory rejects rather than being treated as complete.

All concrete `IEntity` implementations are source-generated discoveries. Family variants collapse to one root and one
physical container. Explicit adapter-pinned and Database-axis roots stay outside the default route. Any unexplained
physical source container rejects the operation so the protocol cannot silently omit stored application data.

## Columns-layout sources (DATA-0183)

DATA-0183 amends DATA-0111's mapping clause. For each default-routed root with an accessor, `Prepare` asks the root's raw
source and target repositories for their catalog-only schema investigation (`IDataEntityRootAccessor.Investigate`, null
when the adapter does not advertise schema investigation (`DataCapabilities.SchemaInvestigation`). A source report whose layout is
`SchemaInvestigationCodes.LayoutColumns` adds:

- `koan.data.cutover.columns-binding` when the report is not read-serviceable (the first refusal is quoted);
- `koan.data.cutover.columns-unmapped` for every `table.column` with no bound property that
  `Koan:Data:Cutover:AcknowledgedUnmappedColumns` does not list (case-insensitive).

A target report whose layout is Columns adds `koan.data.cutover.columns-target`: targets must be empty and the Columns
layout never creates a table. A source container no root explains, or a non-physical one, is left out of the
`source-inventory` blocker when `Koan:Data:Cutover:AcknowledgedSourceContainers` lists its display path or address name
(case-insensitive). The plan and the receipt carry both acknowledgement lists.

The explicit-mapping blocker, the key-type blocker, provider-envelope paging and the DATA-0148 marker are unchanged. The
copy reads the source through the raw typed repository, so an Entity declared `[Storage(ReadOnly = true)]` is copied as a
migration operation under the target's Managed + ReadWrite ceiling; `Koan:Data:Sources:{target}:ReadOnly=false` makes it
writable on the target. Verification compares Koan's canonical encoding of both reads, so the Docker-free proof asserts
the target values against the raw seed literals rather than against what the source adapter decoded.

## Mutation and verification order

`Run()` performs these boundaries in order:

1. Plan outside the serialized boundary.
2. Acquire the authority's single-host transition lease and plan again.
3. Close source writes and target reads/writes; drain admitted mutations.
4. Inspect a third time under the closed barriers.
5. Persist pending intent, then persist `TargetMayContainData` before the first target mutation.
6. For each eligible root, provision the target container, read provider-bounded source pages in Entity-ID order, and
   upsert exact bounded batches.
7. Reread the source, fetch the corresponding target records by exact ID in bounded batches, and compare ID, runtime
   family identity, and canonical record bytes; independently prove equal target cardinality.
8. Persist the new route revision and fresh target content generation with write-through replacement, publish the
   immutable in-memory snapshot, and reopen admission.

Canonical records include a format tag, root identity, runtime family identity, deterministically ordered JSON object
members, explicit type tags, invariant scalar/date/binary encodings, and length framing. Receipts and runtime facts
contain only safe identities, counts, hashes, durations, and correction codes.

A `DateTime` of Kind `Unspecified` is a UTC wall clock (Koan never assumes a zone), so canonical encoding writes it as the
same ticks in UTC; a naive source timestamp therefore equals the value a BSON date reads back. Strings and every other
value compare exactly.

Caller cancellation is honored through verification. Durable commit deliberately ignores caller cancellation once it
begins so the caller cannot receive an ambiguous activation result. Any pre-commit failure keeps the old route active;
if mutation might have occurred, disposal persists target quarantine.

## Coherence outside the operation package

Data Core binds every resolved repository or Direct operation to an immutable route generation. Default-derived
handles additionally bind the authority revision. Repository cache identity includes binding origin; Entity cache keys
receive the physical route namespace explicitly through the compatible route-aware decorator context. Deferred
transactions, transfers, Direct transactions, patch, and predicate-delete hold mutation horizons around their complete
multi-step semantics.

Reads admitted before activation may finish on the old route. A later operation through a retained default-derived
facade fails with `StaleDataRouteException`; streams therefore cannot mix generations between pages. Explicit handles
to the retained old configured source remain valid at its unchanged physical content generation.

## Deliberate exclusions

This package does not provide rolling multi-host cutover, external-writer fencing, incremental replication, merge,
schema transformation, ungraduated-provider transfer, rollback, reverse synchronization, deletion of the old database,
or migration of segmented/managed/transformed/mapped physical slices. Provider-handled ID order is used only for
bounded traversal; target verification is identity-matched because cross-provider string collation is not a Koan
guarantee. Excluded semantics require new architecture envelopes rather than flags on this one.
