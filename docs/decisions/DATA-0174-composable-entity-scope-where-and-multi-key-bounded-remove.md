---
id: DATA-0174
slug: composable-entity-scope-where-and-multi-key-bounded-remove
domain: Data
status: Accepted
date: 2026-11-27
title: Introduce composable awaitable EntityScope<T> via Entity.Where(...) and lift bounded semantic deletion to string, Guid, int, and long keys
related:
  - DATA-0107
  - DATA-0113
  - DATA-0170
  - DATA-0172
  - DATA-0175
---

# DATA-0174: Introduce composable awaitable EntityScope<T> via Entity.Where(...) and lift bounded semantic deletion to string, Guid, int, and long keys

## Context

`EntityModelExtensions` previously grew to over seventy flat static methods with asymmetric capabilities across verbs: numbered `Page(page, size)` and `FirstPage(size)` could not accept a LINQ predicate or partition; `EntityCountAccessor` lacked fluent composition with partitions and JSON filters; `RemoveByQuery` accepted raw JSON strings only and materialized all matching entities into RAM before deletion; `DeleteVisibleInBoundedPages` rejected `Guid`, `int`, and `long` keys despite `QueryStreamCoordinator` supporting stable provider-bounded streaming for all four types; and search verbs could not chain directly onto a filtered scope.

**The business sentence:** narrow an entity set once with `Todo.Where(...)` (or `Todo.InPartition(...)`), and either `await` it directly for a list or chain `.First()`, `.Count`, `.Sort(...)`, `.Page(...)`, `.Stream()`, `.Search(...)`, `.Include(...)`, or `.Remove()` off the exact same zero-allocation scope.

```csharp
var open    = await Todo.Where(t => !t.Done);
var urgent  = await Todo.Where(t => !t.Done).Sort(t => t.Priority).First();
var total   = await Todo.Where(t => !t.Done).Count;
var page    = await Todo.Where(t => !t.Done).Sort("-CreatedAt").Page(1, 25);
var hits    = await Todo.Where(t => !t.Done).Search("webhook timeout", limit: 20);
var purged  = await Todo.Where(t => t.Done && t.UpdatedAt < cutoff).Remove();

await foreach (var item in Todo.Where(t => !t.Done).Stream())
{
    ...
}
```

## Decision

1. **Introduce `readonly struct EntityScope<TEntity>` (`Koan.Data.Core.Querying`).** `EntityScope<TEntity>` wraps an immutable `QueryDefinition` plus optional relationship include edges, exposing `GetAwaiter()` (`TaskAwaiter<IReadOnlyList<TEntity>>`) alongside `.ToList()`, `.WithCount()`, `.First()`, `.Count` (`EntityScopeCountAccessor<TEntity>`), `.Sort(...)`, `.InPartition(...)`, `.Page(page, size)`, `.FirstPage(size)`, `.Page(keyset, after, size)`, `.Stream(batchSize)`, `.Include(...)` / `.Relatives()`, `.Search(...)` / `.SearchScored(...)`, and `.Remove()`.
2. **Project `Where(...)` and `InPartition(...)` as C# 14 static entity members while keeping `Query(...)` compatible.** `TEntity.Where(predicate | filterJson | filter)` and `TEntity.InPartition(partition)` return `EntityScope<TEntity>`. Existing `Query(...)` and `QueryWithCount(...)` overloads remain intact so direct `Task<IReadOnlyList<TEntity>>` callers continue compiling without friction.
3. **Execute `.Remove()` in bounded semantic pages across `string`, `Guid`, `int`, and `long` keys.** `EntityInterceptorPipeline.DeleteVisibleInBoundedPages` is lifted to all provider-stable identifier types (`QueryStreamCoordinator.IsProviderStableIdentifierType`), executing bounded page-by-page deletion on `ProviderBoundedPaging` stores and chunked `FilterPushdownCoordinator` deletion on floor stores (`InMemory`, `Json`) or residual CLR predicates while honoring `Lifecycle` remove hooks and `[SoftDelete]`.

## Consequences

- **Positive:** Filtering, sorting, paging, counting, streaming, searching, graph loading, and bulk removal compose uniformly without combinatorial static overload explosion.
- **Positive:** `Todo.Where(...).Remove()` scales safely in bounded memory across SQL, MongoDB, and floor stores for `string`, `Guid`, `int`, and `long` keys.
- **Neutral:** `EntityScope<TEntity>` is a `readonly struct`, adding zero heap allocation over direct `QueryDefinition` calls.

## Coalescence

- **Owners:** `Koan.Data.Core` (`EntityScope<TEntity>`, `EntityScopeCountAccessor<TEntity>`, `EntityModelExtensions`, `EntityShape`, `Data<TEntity, TKey>`, `EntityInterceptorPipeline.Mutations`).
