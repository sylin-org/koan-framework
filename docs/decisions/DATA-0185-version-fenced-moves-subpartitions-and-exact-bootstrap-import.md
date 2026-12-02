---
id: DATA-0185
slug: version-fenced-moves-subpartitions-and-exact-bootstrap-import
type: ARCHITECTURE
domain: data
audience: [developers, architects, ai-agents]
status: current
date: 2026-12-02
last_updated: 2026-12-02
framework_version: v2.1.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: accepted decision record for Koan v2.2 Track V3 (Frontier dogfood #17, #24, #26, #32, #38, #43, #46); implemented by WP-V3a and WP-V3b
title: Add MutateOrInsert, conditional Mutate, exact bootstrap Import, batched UpsertMany priors, unified base-partition routing, EntityContext.SubPartition, and version-fenced Move
related:
  - DATA-0149
  - DATA-0155
  - DATA-0177
  - DATA-0178
  - DATA-0183
  - DATA-0184
---

# DATA-0185: Add MutateOrInsert, conditional Mutate, exact bootstrap Import, batched UpsertMany priors, unified base-partition routing, EntityContext.SubPartition, and version-fenced Move

> **Status: accepted on 2026-12-02** for Koan v2.2 Track V3 (`WP-V3a` and `WP-V3b`), resolving
> Frontier dogfood items `#17`, `#24`, `#26`, `#32`, `#38`, `#43`, and `#46`.

## Context

Building real multi-partition, brownfield-harvested, and concurrent-writer applications on Koan v2.1
surfaced seven sharp edges across `Koan.Data.Core`:

1. **No race-free mutate-or-insert (`#43`, `#17`).** Callers initializing or incrementing counters and
   projections on demand had to write `Get` + `Insert`/`Save` + `Mutate` retry loops. Furthermore,
   `EntityInterceptorPipeline.Insert` left initial `[Version]` tokens unset (`0`/`null`), so a row
   created via strict `Insert` required an unguarded initial `Upsert` before subsequent CAS updates
   fenced it. Unversioned `Mutate` on non-held repositories also raced silently without a diagnostic.
2. **Unconditional writes on no-op `Mutate` (`#46`).** Watermark bumps and conditional updates had to
   read first or issue unconditional writes that bumped `[Timestamp]` and `[Version]` even when values
   were unchanged.
3. **Brownfield bootstrap and N+1 `UpsertMany` priors (`#38`).** Importing pre-computed rows with
   non-initial `[State]`, `[Timestamp]`, or `[Version]` tokens hit lifecycle state-machine initial-state
   checks and version-CAS failures. Meanwhile, `UpsertMany` with lifecycle handlers issued `N` single-row
   `ReadPrior` calls instead of one batched lookup.
4. **Inconsistent `""` base-partition routing (`#26`).** While `Data<TEntity, TKey>.Delete(id, "")`
   cleared the ambient partition to target the unpartitioned base container, `TEntity.Remove(id, "")`
   threw `ArgumentException`, `Transition(..., partition: "")` treated `""` as `null` (inheriting the
   ambient partition), and `Mutate` lacked partition overloads.
5. **Flat partitions without hierarchical composition (`#24`).** Callers inside an active ambient
   partition had to manually read and concatenate `EntityContext.Current?.Partition` to enter a nested
   sub-partition.
6. **Unfenced `Data.Move` on `[Version]` entities (`#32`).** Cross-partition `MoveTransferBuilder` runs
   could overwrite a newer `[Version]` row in the destination or delete a source row that a concurrent
   `Mutate` had modified after copy.

## Decision

1. **`MutateOrInsert`, strict `[Version]` `Insert`, and unversioned `Mutate` warning (`#43`, `#17`).**
   - Add `Data<TEntity, TKey>.MutateOrInsert` (with `string? partition` overload and `Entity` static
     forwarding) taking `(id, seed, configure, ct)`. When absent, it builds `seed(id)` (normalizing
     identity), applies `configure`, and inserts via conflict-aware `IInsertOnlyRepository` (or `Upsert`
     where insert-only is absent), retrying through bounded `[Version]` CAS `Mutate` on conflict.
   - `EntityInterceptorPipeline.Insert` initializes initial `[Version]` tokens before storage (restoring
     on conflict or failure) so inserted rows enter CAS immediately on the next mutation.
   - `Data<TEntity, TKey>.Mutate` / `MutateOrInsert` emit a once-per-entity-type `KoanLog.DataWarning`
     when running on an entity without `[Version]` over a repository lacking `DataCaps.Write.HeldTransaction`.

2. **Conditional `EntityMutator<TEntity>` and no-op short-circuit (`#46`).**
   - Add `SetIfDifferent<TValue>(member, value)` and `When(predicate, configure)` to
     `EntityMutator<TEntity>`. `Apply` returns whether any operation mutated the entity; when `false`,
     `Data.Mutate` skips `Upsert`, performing zero store writes.

3. **Exact bootstrap `Data.Import` and batched `UpsertMany` priors (`#38`).**
   - Add `Data<TEntity, TKey>.Import` and `TEntity.Import` (default and `string? partition` overloads)
     executing `Repo.UpsertMany` under `TransferFidelityScope.Enter(exact: true)`.
   - Exact fidelity bypasses `Lifecycle` validation, non-identity write stamps, and `[Version]`
     advancement/CAS (`PersistPreparedUpsert` and `PersistPreparedMany`), preserving pre-computed
     `[State]`, timestamps, and `[Version]` tokens while still honoring `StoragePolicy.ReadOnly`,
     data validation, managed scopes, and field transforms.
   - In `EntityInterceptorPipeline.UpsertMany`, prefetch existing rows for all distinct non-default
     keys in one batched `ReadMany` lookup before `Lifecycle.BeginUpsert`.

4. **Unified `""` base partition (`#26`).**
   - `EntityContext.Partition("")` explicitly clears any ambient partition to the base container (`null`),
     while `partition: null` continues to inherit.
   - `TEntity.Remove`, `EntityOperations`, `Transition`, `Mutate`, `MutateOrInsert`, `Import`, and
     `MoveTransferBuilder` (`FromPartition("")` / `ToPartition("")`) treat `""` uniformly as an explicit
     base-partition override rather than throwing or inheriting.

5. **`EntityContext.SubPartition` (`#24`).**
   - `EntityContext.SubPartition(string segment)` validates `segment` and composes `"{current}/{segment}"`
     when an ambient non-empty partition is active, or `"{segment}"` at base scope.

6. **Version-fenced / hold-safe `Data.Move` (`#32`).**
   - `MoveTransferBuilder` gains `.GuardVersions()`, skipping destination writes where destination
     already holds a row with `dest.Version >= source.Version` and fencing source deletion on
     `Version == observedSourceVersion` via `ConditionalDeleteAsync` when supported so concurrent
     source `Mutate` calls are never lost.

## Consequences

- **Positive:** Concurrent counters, watermarks, brownfield bootstrap harvesters, and multi-partition
  moves become concise, race-safe one-line calls across `InMemory`, `Json`, SQL, and document stores.
- **Positive:** `UpsertMany` on lifecycle-enabled entities eliminates N+1 prior reads.
- **Neutral:** All new APIs are additive overloads; existing callers retain identical binary and source
  signatures.
- **Negative / Boundary:** On adapters without `IInsertOnlyRepository` or `IConditionalWriteRepository`,
  `MutateOrInsert` falls back to `Upsert` and cannot serialize concurrent mutations without `[Version]`
  and CAS or held transactions (surfaced once per entity type via `KoanLog`).

## As-built corrections (2026-12-02)

Recorded the same day while writing DATA-0186, after reading the shipped code. The decision text above is
left as accepted; where it differs, the code and these notes are the authority.

- **Decision 5:** `EntityContext.SubPartition` composes `"{current}.{segment}"` (a dot), not
  `"{current}/{segment}"`. Because `.` is also a legal character inside a segment, a nested `t1` + `hot`
  and a flat partition named `t1.hot` are the same container.
- **Decision 6:** source deletion is version-fenced for every `[Version]` entity on a store with
  conditional delete, whether or not `.GuardVersions()` is called. `.GuardVersions()` adds only the
  destination-side skip. A row skipped because the destination already holds an equal or newer version is
  still removed from the source when its source version is unchanged.
- **Decision 6:** `MoveTransferBuilder` also gained `.DeferOnTransactionCommit()`, which queues the move
  until the ambient `EntityContext` transaction commits instead of refusing to run inside one.
