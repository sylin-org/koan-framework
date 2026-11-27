---
id: BUILD-0074
slug: advance-release-train-to-2-0
domain: Operations
status: Accepted
date: 2026-11-27
title: Advance the Koan release train to 2.0
amended_by: BUILD-0075
amends:
  - BUILD-0073
related:
  - DATA-0172
  - WEB-0092
  - AI-0043
  - AI-0044
  - ARCH-0147
  - ARCH-0148
  - ARCH-0085
  - ARCH-0125
  - BUILD-0075
---

# BUILD-0074: Advance the Koan release train to 2.0

> **Amended by [BUILD-0075](BUILD-0075-stateless-provenance-per-package-releases.md).** Release train
> `2.0` (`[2.0.x, 3.0.0)`) remains in force; per-project `version.json` and `dependency-versions.json`
> files are replaced by root `/version.json` and NuGet-provenance release planning.

## Context

Greenfield Waves 1–8 introduced intentional major breaking API changes across the public application
surface:

- Plain `Entity`, `Entity<TKey>`, `IConfiguredEntity`, and C# 14 extension members replacing CRTP
  `Entity<TEntity>` ([DATA-0172](DATA-0172-retire-crtp-entity-of-t-for-plain-entity-and-csharp-14-extensions.md));
- Four-tier single-generic entity controllers (`EntityController<T>`, `EntityReadController<T>`,
  `EntityWriteController<T>`, `EntityBulkController<T>`) and governed `[Mcp]` verbs replacing dual-type
  `EntityController<TEntity, TKey>` and `[McpEntity]` ([WEB-0092](WEB-0092-four-tier-single-generic-entity-controllers-and-governed-mcp-verbs.md));
- Compiled `EntityShape<T>`, `AiWorkRegistry`, and `KOAN001`–`KOAN009` analyzers ([ARCH-0147](ARCH-0147-compile-time-shapes-analyzers-and-nativeaot-readiness.md));
- The unified `Ai` static facade, declarative `IAiWork<TIn, TOut>`, and dual Cloud/CLI/local provider
  switchboard (`Koan:Providers`) replacing `Client.*` ([AI-0043](AI-0043-declarative-ai-work-verbs-and-system1-system2-judge-cascade.md),
  [AI-0044](AI-0044-dual-cloud-and-subscription-cli-adapters-with-sandboxed-attachments.md),
  [ARCH-0148](ARCH-0148-universal-koan-providers-switchboard-and-per-verb-routing.md)).

Retired `1.0.0` packages remain present on `nuget.org` from pre-announcement verification. Under
[ARCH-0085](ARCH-0085-versioning-compatibility-and-automation.md), NuGet dependencies between `Sylin.Koan.*`
packages resolve within `[current, nextMajor)`. Keeping the release line at `1.0` would allow `[1.0.x, 2.0.0)`
ranges to mix `1.0.0` packages on `nuget.org` with the new surface at restore time.

## Decision

**Advance the shared NBGV compatibility line from `1.0` (`[1.0.x, 2.0.0)`) to `2.0` (`[2.0.x, 3.0.0)`).**

1. **All 101 `version.json` manifests move to `"version": "2.0"`.** Root `version.json` and all 100
   packable project `version.json` manifests start the `2.0` train cleanly at `2.0.0`, with
   `dependency-versions.json` stamps aligned to `2.0.0`.
2. **Central baseline target advances to `2.0.0`.** `KoanTrainBaselineVersion` in
   `Directory.Build.targets` moves from `1.0.0` to `2.0.0`.
3. **`KoanHasPublishedBaseline` remains `false` until `2.0.0` is published.** Per the announcement-gate
   posture of [BUILD-0073](BUILD-0073-compatibility-posture-before-announcement.md), Pack-time baseline
   diffing stays disabled until `2.0.0` lands on `nuget.org`, then turns on against `2.0.0`.
4. **Templates and starter guidance float on `[2.0.0, 3.0.0)` (`Version="2.*"`).** Consumers adopting Koan
   `2.0` cannot accidentally resolve retired `1.0.0` packages from `nuget.org`.

## Consequences

- **Restore-time isolation from `1.0.0`.** Bounded `ARCH-0085` compatibility ranges (`[2.0.x, 3.0.0)`)
  and template `Version="2.*"` references firewall every `2.x` package from retired `1.0.0` artifacts on
  `nuget.org`.
- **Clean per-project version evolution resumes under [ARCH-0125](ARCH-0125-per-project-package-versions.md).**
  Every package begins `2.x` at `2.0.0` and advances independently from subsequent commits touching its
  sources or dependency closure.
- **Documentation, skills, and CI gates align on `2.0` / `2.x`.** Public front-door docs, skill
  verification defaults, generated surface contracts, and baseline tests reference the `2.x` train.

## References

- [BUILD-0073: Compatibility posture before announcement](BUILD-0073-compatibility-posture-before-announcement.md)
- [ARCH-0085: Versioning, compatibility, and automation](ARCH-0085-versioning-compatibility-and-automation.md)
- [ARCH-0125: Each package owns its version on one shared compatibility train](ARCH-0125-per-project-package-versions.md)
- `Directory.Build.targets`, `version.json`, and `tests/Koan.Packaging.Tests/PackageTrainBaselinePolicyTests.cs`
