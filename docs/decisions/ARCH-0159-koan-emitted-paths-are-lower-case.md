---
id: ARCH-0159
slug: koan-emitted-paths-are-lower-case
domain: ARCH
status: Accepted
date: 2026-12-10
title: Every path Koan emits is lower case, and one owner answers whether two paths are the same place
related:
  - ARCH-0151
  - DATA-0143
  - DATA-0147
---

# ARCH-0159: Every path Koan emits is lower case, and one owner answers whether two paths are the same place

## Context

Koan runs on file systems that fold letter case (Windows, macOS by default) and on ones that do
not (Linux). Three things were wrong on the second kind.

- Koan wrote mixed-case names of its own: `Koan.sqlite`, `Koan.duckdb`, the active-route record
  under `.Koan/` while everything else lived under `.koan/`, and JSON adapter files named after
  the entity type (`Todo.json`). On Linux `.Koan` and `.koan` are two directories.
- The SQLite and JSON adapters, and DuckDB's connection key, decided "is this the same store" by
  upper-casing the path. On Linux `/data/App.db` and `/data/app.db` are two files; the adapters
  called them one, so a held transaction could share one connection between them and a Move
  between them was refused as a move onto itself. DuckDB's store identity used the path as
  written, so one adapter held two answers.
- Seven other places compared paths by a private rule, and they disagreed with each other about
  macOS.

Storage keys and containers were already lower case (owner ruling of 2026-12-03).

## Decision

1. **What Koan emits is lower case.** `LocalRoute.Spell` is the spelling. `LocalRoute.Of` applies
   it to the default location, and `LocalRoute.Combine` applies it to every segment placed under a
   route. A name that reaches disk through `LocalRoute` cannot be mixed case.
2. **What the operator configures is used as written.** A connection string's `Data Source`, a
   configured directory, an absolute path: these name a place that already exists. Koan never
   respells them.
3. **`LocalRoute` answers identity.** `Identity`, `SamePath`, `PathComparer` and `PathComparison`
   follow the platform: spellings that differ only by case are one place where the file system
   folds case, and two where it does not. No adapter folds a path itself.
4. **Default names are lower case:** `.koan/data/koan.sqlite`, `.koan/data/koan.duckdb`,
   `.koan/analytics/koan.duckdb`, `.koan/data/active-route.json`.
5. **The JSON adapter is a case-folding store**, like the relational adapters that lower-case
   identifiers. It issues lower-case container names and partition tokens through the name
   grammar. A scope-axis value or routed source with an upper-case letter is refused by the name
   issuer. An explicit `[Storage(Name)]` is held as written and reaches disk lower case.
6. **A partition is one name however it is cased or padded.** `PartitionName.Normalize` (trimmed,
   lower case) is its one spelling. The ambient context holds a partition in that spelling, so the
   name issuer, the entity cache key, a job's work route, the outbox and the vector model guard
   all read the same value; a partition that arrives another way (a parameter, a query, a stored
   record) is normalized through the same function. `Acme` and `acme` are the same partition on
   every store, not one container on a case-folding store and two on another.

## Consequences

- On Windows and macOS the default files do not move: the old and new spellings are the same
  file. The store identity digest is unchanged for SQLite and JSON. It changes for DuckDB, whose
  identity now folds case like the others.
- The JSON adapter's individual-files layout percent-encoded upper-case letters, so a container
  directory such as `%54odo` is now `todo` on every platform.
- A replicated storage profile's state directory is lower case; profile names were already
  matched without regard to case.
- On Linux the default files have new names. An application that ran an earlier build there
  renames `Koan.sqlite`, `Koan.duckdb` and `.Koan/data/active-route.json` before starting, or
  configures the old path explicitly. A store identity digest on Linux is now computed from the
  path as written, so a durable route record written by an earlier build no longer matches.
- Two files that differ only by case are two stores on Linux, with separate gates, transactions
  and transfer proofs.
- On a store that keeps letter case in names (MongoDB, Redis, the vector stores), a container
  written under a mixed-case partition has a new name: `Todo#Acme` is now `Todo#acme`. An
  application that used mixed-case partitions there renames those containers, or the data is not
  found. `EntityContext.Current.Partition` reads back lower case.
- A new path owner is not needed for a new adapter: placing files through `LocalRoute` is enough.
