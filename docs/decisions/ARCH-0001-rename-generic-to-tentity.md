---
id: ARCH-0001
slug: ARCH-0001-rename-generic-to-tentity
domain: ARCH
status: Accepted
date: 2025-08-16
amended_by: DATA-0172
---

# ADR 0001: Rename public generic parameter from TAggregate to TEntity

> **Amended by [DATA-0172](DATA-0172-retire-crtp-entity-of-t-for-plain-entity-and-csharp-14-extensions.md) (2026-11-27):** CRTP `Entity<TEntity>` base classes are retired in favor of plain `Entity`, `Entity<TKey>`, and C# 14 `extension<TEntity>(TEntity)` members; `TEntity` remains the canonical generic parameter name on controllers and helpers.

Context
- Public APIs used `TAggregate` historically, but the domain-facing base is `Entity<T>`, and the codebase moved to a domain-centric vocabulary.

Decision
- Rename all public generic parameters `TAggregate` → `TEntity` across Koan abstractions and implementations.
// Updated later by ADR 0009 to unify on `IEntity<TKey>`; aggregate root remains a doc concept.

Consequences
- API clarity: aligns generics with `Entity<T>` and common DDD naming.
- Source-compatible for most consumers using type inference; binary compatibility not impacted since parameter names are non-breaking.
- Docs updated accordingly.

References
- PR: Rename sweep across Koan; samples and tests updated.
