---
uid: reference.modules.Koan.data.inmemory
title: Koan.Data.Connector.InMemory - Technical Reference
description: Process-local Entity data adapter and conformance oracle.
packages: [Sylin.Koan.Data.Connector.InMemory]
source: src/Connectors/Data/InMemory/
---

## Contract

`InMemoryAdapterFactory` registers direct provider `inmemory` with priority `-100`. `memory` is a compatible
provider alias. It does not declare itself an automatic floor. Selection follows Data.Core's normal context, Entity
attribute, configured source, direct-reference, automatic-floor, and priority rules; the connector adds no separate
registration API.

`Runtime/InMemoryStore<TEntity,TKey>` implements the five record primitives. `Runtime/InMemoryState` owns one
finite host-local registry keyed by routed source, Entity root, and framework-issued container. Values use Data
Core's root-aware Entity codec and are materialized anew on every read. Process exit discards every dictionary.

## Capabilities

`DataCaps.Write.InsertOnly` is implemented with `ConcurrentDictionary.TryAdd` on the physical identity
map. Managed-field snapshots and Entity family serialization are retained; no preliminary read is used
to prove absence. Conditional mutations compare the observed record when replacing or removing it.
Default identities reject before native dispatch; the ordinary Entity write plan generates string/Guid
keys, while numeric keys require an explicit non-default value.

The record path reports:

- `FilterExecutionProfile(InMemory, SupportsBoundedCandidates: true)`;
- bulk upsert;
- bulk delete; and
- ordered batch execution without an atomic guarantee.

It does not declare `DataCaps.Query.ProviderBoundedPaging`. Its query path starts from the resident
full-source dictionary, so slicing a numbered page is not evidence of provider-bounded traversal.

The Data record path supplies managed-field guards, isolation modes, instructions, and the provider-neutral
Entity contract. The connector receives issued keys, issued containers, and explicit managed values.

The factory publishes the same executable claims and rejects two inapplicable source decisions rather than silently
weakening them: physical `Map<T>` declarations and `StorageLifecycle.External`. `RequireAtomic=true` rejects before
dispatch because the framework lowers the batch into non-atomic store operations.

## Streaming boundary

- Store scans yield detached rows on demand. The framework applies filters and completes the order, including the
  identity tie-breaker, before `AllStream` and `QueryStream` can yield their first result.
- Numbered pages use the entire eligible set. A bounded-candidate query reports overflow and returns an empty
  page when the scan finds more source records than its explicit budget.

## Concurrency and isolation

Each physical store is a `ConcurrentDictionary`. Warm lookup is lock-free; only creation misses enter the reservation
gate. The host owns at most 4096 source/root/container stores; exceeding the bound rejects before another store is
published. Writes serialize detached snapshots and reads deserialize fresh values, so POCO references are never the
persistence boundary. Individual key operations and the connector's batch contract are process-local. There is no
cross-process coordination, durable journal,
replication, backup, or restart recovery.

`EntityContext.Partition` changes the physical store. Routed data sources also remain distinct. Test
hosts must still own their ambient `AppHost`; `Sylin.Koan.Testing` enters a flow-scoped host around
every inherited Entity battery.

## Evidence

`Koan.Data.Connector.InMemory.Tests` covers CRUD, filtering/capabilities, sorting, batch behavior,
instructions, isolation modes, partitions, host ownership, and managed-field no-leak behavior. The
suite covers detached nested-object and collection mutation, root and variant round trips, ordered scan-backed
streams, exact pages, candidate budget overflow, and the finite host-state boundary.

## Unsupported

- persistence after process exit;
- multiple processes or nodes;
- production backup/recovery;
- unbounded-data performance claims; and
- parity with a provider capability the connector does not declare.

## References

- [DATA-0107 provider-bounded Entity streams](../../../../docs/decisions/DATA-0107-provider-bounded-entity-streams.md)
- [Entity access and streaming](../../../../docs/guides/data/entity-access-and-streaming.md)

`ConcurrentDictionary.TryUpdate` compares the observed snapshot at replacement time. A save or delete between
observation and exchange prevents a stale replacement. The Data evaluator applies exact scalar guards to the
Entity body and evaluates scope fields against the managed values sidecar.
