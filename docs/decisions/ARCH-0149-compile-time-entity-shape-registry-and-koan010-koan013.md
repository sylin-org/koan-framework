---
id: ARCH-0149
slug: compile-time-entity-shape-registry-and-koan010-koan013
domain: Architecture
status: Accepted
date: 2026-11-27
title: Emit compile-time GeneratedEntityShape descriptors via RegistrySourceGenerator, replace string-matched traits with IEntityTraitAttribute, and add KOAN010-KOAN013
related:
  - ARCH-0115
  - ARCH-0147
  - DATA-0172
  - SEC-0041
---

# ARCH-0149: Emit compile-time GeneratedEntityShape descriptors via RegistrySourceGenerator, replace string-matched traits with IEntityTraitAttribute, and add KOAN010-KOAN013

## Context

`ARCH-0147` and `DATA-0172` centered Entity metadata and dispatch on `EntityShape<TEntity>`. However, `EntityShape.Create(Type)` and the `EntityShape<TEntity>` constructor still relied on runtime `MakeGenericType`, `Activator.CreateInstance`, `PropertyInfo` scans, and `Expression.Lambda(...).Compile()` for `Id` accessors, property lookups, and `EntityOperations<TEntity, TKey>` instantiation, while `EntityShape` detected `[SoftDelete]` and `[Audit]` via fragile full-type-name string comparisons. Under NativeAOT, `Expression.Compile()` falls back to the expression interpreter and `MakeGenericType` over value-type keys requires broad assembly root preservation.

**The business sentence:** every concrete `Entity` in a compiled assembly gets a zero-reflection, NativeAOT-safe shape and compile-time guardrail checks automatically during `dotnet build`, with no change to application code.

## Decision

1. **Introduce `EntityShapeRegistry` and `GeneratedEntityShapeSpec<TEntity>` in `Koan.Data.Core.Model`.** When `Koan.Data.Core` is referenced in a compilation, `RegistrySourceGenerator` emits `EntityShapeRegistry.Register<TEntity, TKey>(...)` inside the assembly's `[ModuleInitializer]`, supplying compiled static delegates for `Id` read/write, property getter lookup, root/variant lineage, storage bindings, and entity traits, and instantiating `EntityOperations<TEntity, TKey>` directly without `MakeGenericType` or `Activator.CreateInstance`. Runtime reflection remains strictly as a fallback for dynamically constructed or private test types.
2. **Replace string-matched entity trait detection with `IEntityTraitAttribute`.** `Koan.Data.Abstractions.Annotations` defines `EntityTraitKind` (`SoftDelete`, `Audited`, `StreamsChanges`) and `IEntityTraitAttribute`. `SoftDeleteAttribute`, `AuditAttribute`, and `StreamChangesAttribute` implement `IEntityTraitAttribute`, while `EntityShape.IsSoftDelete` continues evaluating per-host `OperationOverrideRegistry.ForDelete(EntityType)` dynamically alongside the declared trait.
3. **Extend `EntityAnnotationAnalyzer` with `KOAN010`–`KOAN013`:**
   - **`KOAN010`:** Invalid or duplicate `[Version]` / `[ConcurrencyToken]` / `[ConcurrencyCheck]` declarations (must be a single readable/writable `long`, `int`, or `string` property).
   - **`KOAN011`:** Reserved (`__koan_type`) or case-insensitive colliding public property names on an `IEntity` hierarchy.
   - **`KOAN012`:** `[Privileged]` or `[Classified]` property referenced in `[Embedding]` / `[Embed]` `Template` or `Properties` without `[AllowClassifiedAi]` (or `[Secret]`, which is never embeddable).
   - **`KOAN013`:** Conflicting sensitivity declarations on a single property (e.g., combining `[Privileged]` directly with `[Classified]`, or marking an `[IgnoreStorage]` / `[NotMapped]` property `[Classified]`).

## Consequences

- **Positive:**Compiled application and connector entities resolve `EntityShape<TEntity>.Current` without runtime `MakeGenericType`, `Activator.CreateInstance`, or `Expression.Compile()`.
- **Positive:** Misconfigured concurrency tokens, property name collisions, and embedding sensitivity leaks surface immediately as IDE/build diagnostics instead of failing at runtime.
- **Negative / Neutral:** Dynamically generated or nested-private test entity types transparently fall back to the existing reflection constructor.

## Coalescence

- **Owners:** `Koan.Data.Abstractions` (`IEntityTraitAttribute`, `EntityTraitKind`), `Koan.Data.Core` (`EntityShape`, `EntityShapeRegistry`, `GeneratedEntityShapeSpec<TEntity>`), `Koan.Data.SoftDelete` (`SoftDeleteAttribute`), `Koan.Web` (`AuditAttribute`), and `Koan.Core.Registry.Generators` (`RegistrySourceGenerator`, `EntityAnnotationAnalyzer`).
