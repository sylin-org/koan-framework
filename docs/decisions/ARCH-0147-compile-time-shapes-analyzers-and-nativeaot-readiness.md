---
id: ARCH-0147
slug: compile-time-shapes-analyzers-and-nativeaot-readiness
domain: Architecture
status: Accepted
date: 2026-11-27
title: Compile-time EntityShape<T>, AiWorkRegistry, Roslyn analyzers KOAN001-KOAN009, and NativeAOT readiness
amends:
  - ARCH-0093
  - CORE-0072
related:
  - ARCH-0115
  - ARCH-0116
  - DATA-0172
  - AI-0043
---

# ARCH-0147: Compile-time EntityShape<T>, AiWorkRegistry, Roslyn analyzers KOAN001-KOAN009, and NativeAOT readiness

## Context

Retiring CRTP (`DATA-0172`) and moving to plain `Entity` + `Entity<TKey>` alongside declarative AI work types (`AiAgent`, `AiJudge`, `AiPlaybook`) created two pressures:

1. **Runtime reflection cost and NativeAOT fragility.** Operations that inspect an entity's key type, storage binding, `[Parent]` relationships, `[Timestamp]` concurrency tokens, validation metadata, or AI work attributes (`[Prompt]`, `[Tools<...>]`, `[AiEvaluator]`) via ad-hoc runtime reflection risk linker trimming failures under `PublishAot=true` and duplicate metadata discovery across pillars.
2. **Silent annotation mistakes until runtime.** Combining `[Classified]` with `[Index]` or `[Lexical]`, pointing `[Parent(typeof(X))]` at a non-entity, referencing an un-exposed entity in `[Tools<T>]`, leaking a `[Classified]` property into a `[Prompt]` template, or misspelling `{Property}` placeholders previously surfaced only at boot or during a live call.

**The business sentence:** compile entity and AI shapes once, catch semantic mistakes in the compiler, and ship single-binary NativeAOT executables without reflection surprises.

## Decision

1. **Establish compiled `EntityShape<TEntity>` as the single runtime entity descriptor.** `Koan.Data.Core.Model.EntityShape<TEntity>` compiles and caches an entity's non-key-generic `IEntityOperations<TEntity>` bridge, key parsing/formatting (`TryParseKey`), `EntityStorageBinding`, `CompiledParentEdge` batched parent loaders, `VersionTokenSpec` optimistic concurrency accessors, and validation metadata — eliminating per-call runtime reflection over domain entities and relationships.
2. **Establish `AiWorkRegistry` for precompiled AI work descriptors.** `RegistrySourceGenerator` emits compile-time `AiWorkDescriptor` registrations into `Koan.AI.AiWorkRegistry` (prompt templates, `[Tools<...>]` entity types, evaluator thresholds, source/model hints) alongside `IConfiguredEntity` and `AiPlaybook` discovery, so `AiAgentRunner` and `AiJudge` read precompiled descriptors before touching reflection.
3. **Ship `EntityAnnotationAnalyzer` enforcing `KOAN001`–`KOAN009` at compile time.** `Koan.Core.Registry.Generators` reports actionable build diagnostics whenever entity or AI declarations contradict framework invariants:
   - `KOAN001`: `[Index]` or `[Lexical]` combined with `[Classified]`, `[IgnoreStorage]`, or `[NotMapped]`.
   - `KOAN002`: `[Classified]` applied to a property that is not a readable, writable, non-init `string`.
   - `KOAN003`: `[Parent(typeof(T))]` targeting a type that does not implement `Koan.Data.Abstractions.IEntity`.
   - `KOAN004`: `[Timestamp]` or `[Parent]` combined with `[IgnoreStorage]`, `[NotMapped]`, or `[Classified]`.
   - `KOAN005`: `[Understand<T>]` target missing an accessible writable non-init property assignable from `T`.
   - `KOAN006`: `[Classified]` property (including `[Pii]`, `[Phi]`, `[Pci]`, `[Secret]`) referenced in a `[Prompt]` template or prompt string interpolation without `[AllowClassifiedAi]`.
   - `KOAN007`: `[Understand<T>]` using `object` or `dynamic` (or declaring public readable properties of type `object` or `dynamic`), preventing strict JSON Schema generation.
   - `KOAN008`: `AiAgent` declaring `[Tools<T>]` where entity `T` lacks `[Mcp]` or `[McpEntity]`.
   - `KOAN009`: `[Prompt]` or `[Embed]`/`[Embedding]` template referencing an unknown `{Property}` placeholder not declared on the bound input type.
4. **Promote NativeAOT (`dotnet publish -p:PublishAot=true`) to a first-class verified capability.** Source-generated registries (`KoanRegistry`, `AiWorkRegistry`, `IConfiguredEntity`), `EntityShape<TEntity>`, and compile-time analyzer validation ensure single-binary AOT applications boot and execute data, AI, and web surfaces without depending on un-rooted reflection scans.

## What this amends

- **ARCH-0093:** advances NativeAOT readiness beyond assembly trim-root descriptors by eliminating runtime reflection over domain entities, relationships, concurrency tokens, and AI work types via `EntityShape<TEntity>` and `AiWorkRegistry`.
- **CORE-0072:** extends `RegistrySourceGenerator` with `IConfiguredEntity`, `AiWorkRegistry`, `AiPlaybook`, and compile-time `EntityAnnotationAnalyzer` diagnostics (`KOAN001`–`KOAN009`).

## Consequences

- **Positive:** Misconfigurations around classified data, parent edges, tool exposure, and prompt templates fail during `dotnet build` rather than in production.
- **Positive:** Single-generic controllers (`WEB-0092`) and non-CRTP entities (`DATA-0172`) share one compiled `EntityShape<TEntity>` dispatch path.
- **Negative / Trade-offs:** Applications authoring dynamic untyped schemas (`object`/`dynamic`) for `[Understand<T>]` are rejected by `KOAN007` and must define concrete DTOs.

## Coalescence

- **Owner:** `Koan.Core.Registry.Generators` (`RegistrySourceGenerator`, `EntityAnnotationAnalyzer`), `Koan.Data.Core` (`EntityShape<TEntity>`), and `Koan.AI` (`AiWorkRegistry`).
