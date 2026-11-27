---
id: DATA-0172
slug: retire-crtp-entity-of-t-for-plain-entity-and-csharp-14-extensions
domain: Data
status: Accepted
date: 2026-11-27
title: Retire CRTP Entity<TEntity> in favor of plain Entity, Entity<TKey>, and C# 14 extension members
amends:
  - ARCH-0001
  - ARCH-0106
related:
  - DATA-0009
  - DATA-0059
  - ARCH-0113
  - ARCH-0147
  - DATA-0171
---

# DATA-0172: Retire CRTP Entity<TEntity> in favor of plain Entity, Entity<TKey>, and C# 14 extension members

## Context

Koan originally adopted the Curiously Recurring Template Pattern (CRTP) — `public class Todo : Entity<Todo>`, `Entity<TEntity, TKey>`, `MediaEntity<TEntity>`, `StorageEntity<TEntity>`, and `CanonEntity<TEntity>` — because earlier C# versions lacked a mechanism to project static type-scoped operations (`Todo.Get`, `Todo.All`, `Todo.Query`, `Todo.Count`) onto subclasses without repeating the derived type as a generic type argument on the base class.

CRTP carried recurring costs across applications, modules, and framework internals:

- **Noisy domain declarations.** Every entity repeated its own type name in its inheritance clause (`class Customer : Entity<Customer>`), and changing key types forced switching between `Entity<T>` and `Entity<T, TKey>`.
- **Closed inheritance and composition.** Subclassing a domain entity or introducing shared base types required awkward generic propagation (`abstract class AuditedEntity<TSelf> : Entity<TSelf>`), and specialized bases (`MediaEntity<T>`, `StorageEntity<T>`, `CanonEntity<T>`) duplicated the same CRTP wrapper pattern.
- **Generic constraints everywhere.** Controllers, services, and helpers had to thread both `TEntity` and `TKey`, leaking key-type plumbing into surfaces that only cared about `IEntity`.

C# 14 static and instance `extension<TEntity>(TEntity) where TEntity : class, IEntity` members eliminate the original reason CRTP existed.

**The business sentence:** declare an entity with `Entity` (or `Entity<TKey>` when you choose the key type), and let the language supply every static and instance verb without repeating the class name.

```csharp
public class Todo : Entity
{
    public string Title { get; set; } = string.Empty;
    public bool Done { get; set; }
}

public class Sensor : Entity<string>
{
    public double Reading { get; set; }
}

var todo = await new Todo { Title = "Ship it" }.Save();
var open = await Todo.Query(item => !item.Done);
var count = await Todo.Count;
await todo.Remove();
```

## Decision

1. **Retire all CRTP entity base classes.** `Entity<TEntity>`, `Entity<TEntity, TKey>`, `MediaEntity<TEntity>`, `StorageEntity<TEntity>`, and `CanonEntity<TEntity>` are retired and removed.
2. **Adopt plain non-generic `Entity` as the default base class.** `Entity` (`Koan.Data.Core.Model.Entity : Entity<string>`) provides automatic GUID v7 `string Id` generation on first access while allowing explicit override. Specialized pillar bases follow the same non-CRTP form: `StorageEntity : Entity, IStorageObject`, `MediaEntity : StorageEntity, IMediaObject`, and `CanonEntity : Entity, ICanonModel`, all inheriting common non-generic `EntityBase : IEntity`.
3. **Retain single-generic `Entity<TKey>` strictly for explicit/non-UUID keys.** `Entity<TKey> : EntityBase, IEntity<TKey> where TKey : notnull` is used when an entity chooses an explicit or natural key (`Entity<int>`, `Entity<Guid>`, or `Sensor : Entity<string>` without automatic GUID v7 generation).
4. **Deliver Entity static and instance verbs via C# 14 extension members.** `EntityModelExtensions` defines `extension<TEntity>(TEntity entity) where TEntity : class, IEntity`, projecting static type-scoped members (`Get`, `All`, `Query`, `QueryStream`, `AllStream`, `Page`, `FirstPage`, `Count`, `Lifecycle`, `Batch`, `Copy`, `Move`, `Mirror`, `Upsert`, `RemoveAll`) and instance verbs (`Save`, `Remove`, and related persistence helpers) directly onto every `IEntity` type without CRTP inheritance.
5. **Dispatch through compiled `EntityShape<TEntity>`.** Every `EntityModelExtensions` call dispatches to `EntityShape<TEntity>.Current.Ops` (`IEntityOperations<TEntity>` backed by `EntityOperations<TEntity, TKey>`), keeping `TKey` encapsulated inside the shape rather than exposing `TKey` in application-facing entity signatures.
6. **Adopt `IConfiguredEntity` for declarative entity configuration.** Entities declare lifecycle hooks, state transitions (`DATA-0171`), schedules, event handlers, or analytics rules by implementing `IConfiguredEntity` (`static abstract void Configure()`), discovered at compile time by `RegistrySourceGenerator` and invoked once per host inside `AddKoan()`'s composition scope (`KoanCompositionScope`).

## What this amends

- **ARCH-0001:** retires the `Entity<TEntity>` CRTP base pattern while preserving `TEntity` as the canonical type parameter name in generic helpers and controllers.
- **ARCH-0106:** retains the Entity Semantics Contract and C# 14 module-facet model, replacing `Entity<T>` CRTP inheritance with plain `Entity` / `Entity<TKey>` + `extension<TEntity>(TEntity)` static and instance members.

## Consequences

- **Positive:** Domain models read as plain C# classes (`class Todo : Entity;`), inheritance hierarchies work naturally without CRTP propagation, and `TKey` is no longer leaked into every generic signature.
- **Positive:** Specialized bases (`MediaEntity`, `StorageEntity`, `CanonEntity`) share one plain inheritance chain over `Entity` and `EntityBase`.
- **Negative / Migration:** Existing CRTP declarations (`class Foo : Entity<Foo>`) must be updated to `class Foo : Entity` (or `class Foo : Entity<TKey>` for non-UUID keys).

## Coalescence

- **Owner:** `Koan.Data.Core` (`EntityBase`, `Entity<TKey>`, `Entity`, `EntityModelExtensions`, `EntityShape<TEntity>`) and `Koan.Core` (`IConfiguredEntity`).
- **Specialized bases:** `Koan.Storage` (`StorageEntity`), `Koan.Media.Core` (`MediaEntity`), and `Koan.Canon` (`CanonEntity`).
