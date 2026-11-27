---
id: BUILD-0075
slug: stateless-provenance-per-package-releases
domain: Operations
status: Accepted
date: 2026-11-27
title: Stateless NuGet-provenance per-package releases
amends:
  - ARCH-0125
  - BUILD-0074
related:
  - ARCH-0085
  - BUILD-0073
  - BUILD-0074
---

# BUILD-0075: Stateless NuGet-provenance per-package releases

## Context

[ARCH-0125](ARCH-0125-per-project-package-versions.md) achieved independent per-package patch versions
on a shared compatibility train, but carried heavy repository ceremony:

1. **201 `version.json` files** (1 root + 100 per-project `version.json` with manually calibrated
   `versionHeightOffset` values and identical `pathFilters`);
2. **100 `dependency-versions.json` stamp files** requiring pre-release `stamp-dependents` runs and
   synthetic commits so a Core fix could reach unchanged downstream packages;
3. **`Nerdbank.GitVersioning` (`nbgv`)** CLI + MSBuild packages and strict `main` fast-forward
   history checks so commit height stayed identical between branches;
4. **100× `dotnet pack` invocations** each rebuilding projects sequentially, and a manual
   `KoanHasPublishedBaseline` flag flip documented in
   [BUILD-0073](BUILD-0073-compatibility-posture-before-announcement.md).

Because `<PublishRepositoryUrl>true</PublishRepositoryUrl>` already stamps `<repository commit="<sha>" />`
into every packed package's `.nuspec` on `nuget.org`, NuGet and Git together already hold the exact
provenance needed to compute independent package versions without any per-project manifest files in Git.

## Decision

**Retire per-project `version.json`, `dependency-versions.json`, `Nerdbank.GitVersioning`, and
`stamp-dependents`. Derive every release plan statelessly from `nuget.org` `.nuspec` provenance and
the Git DAG (`Koan.Packaging plan-release`).**

1. **One `version.json` at the repository root.** Only `/version.json` (`{ "version": "2.0" }`) defines
   the compatibility train. `RepositoryInspector` rejects any per-project `version.json` so file sprawl
   cannot return, and `Directory.Build.props` / `templates/Directory.Build.props` default
   `$(Version)` to `$(KoanReleaseTrain).0` (`2.0.0`).
2. **Release planning in C# (`ReleasePlanner`, `Koan.Packaging plan-release`).** For the active
   inventory in topological `PackageGraph` order:
   - Query `https://api.nuget.org/v3-flatcontainer/{id}/index.json` (16-way parallel) to find the
     highest published `2.0.<patch>` and fetch its `.nuspec` `<repository commit="..." />`.
   - Diff `publishedCommit..HEAD` once per unique published commit (`git diff --name-only`). A package
     is directly changed if shared build inputs (`Directory.Build.props`, `Directory.Build.targets`,
     `Directory.Packages.props`, `global.json`, `version.json`, `build/`, or
     `src/Koan.Core.Registry.Generators/` for `Sylin.Koan.Core`) or its own project directory changed,
     or if commit lineage is missing/non-ancestor.
   - Propagate once in topological order: any package whose direct `ProjectReference` is publishing in
     this release — or already published ahead of it from an interrupted partial release — advances to
     `2.0.<maxPatch + 1>`. Unchanged leaves keep their published version with `publish: false`.
3. **One generated MSBuild props file (`package-versions.g.props`, `$(KoanReleaseVersionsProps)`).**
   `plan-release --props` emits `<Version>`, `<VersionPrefix>`, `<PackageVersion>`, and (when an older
   `2.0.*` already sits on NuGet) `<KoanPublishedBaselineVersion>` per `$(PackageId)`.
   `Directory.Build.targets` imports `$(KoanReleaseVersionsProps)`, enabling:
   - Single-pass parallel `dotnet build Koan.sln` followed by `--no-build` packing per changed library;
   - Exact `[X.Y.Z, (X+1).0.0)` bounded dependency ranges via `build/compat-ranges.targets`; and
   - **Automatic per-package API compat baseline validation** whenever `<KoanPublishedBaselineVersion>`
     is non-empty on an assembly package (`IncludeBuildOutput != false`), eliminating the manual
     post-announcement flag flip.
4. **Resilient workflow, template smoke check, and keyless NuGet OIDC.** `.github/workflows/release.yml`
   supports `push: [main]` and `workflow_dispatch` (`dry_run`), writes `plan-release --markdown` to
   `$GITHUB_STEP_SUMMARY`, pushes with retry around `--skip-duplicate`, verifies `Sylin.Koan.Templates`
   with `dotnet new install` + `dotnet new koan-web` in `verify-release.ps1`, supports keyless NuGet
   OIDC (`vars.NUGET_USER`) with `secrets.NUGET_API_KEY` fallback, and publishes an immutable GitHub
   Release + tag after push succeeds.

## Consequences

- **200 fewer generated/tracked files** (`100` `version.json` + `100` `dependency-versions.json`) and
  zero `Nerdbank.GitVersioning` tool/package dependencies.
- **No synthetic pre-release commits and no fast-forward branch trap.** Normal PR merges to `main`
  compute identical per-package versions directly from what actually landed on `nuget.org`.
- **Self-healing partial releases and single-build packing speed.** If a NuGet push fails mid-graph, the
  next run sees the pushed dependency commit ahead of lagging dependents and plans only the remainder;
  solution build runs once instead of N times.
- **Automatic baseline protection post-2.0.0.** Each assembly package validates against its exact
  prior `2.0.*` NuGet artifact once published, while local builds remain fast (`KoanHasPublishedBaseline=false`).

## References

- `tools/Koan.Packaging/Services/ReleasePlanner.cs`, `Models/ReleasePlan.cs`, `Services/RepositoryInspector.cs`
- `Directory.Build.props`, `Directory.Build.targets`, `build/compat-ranges.targets`
- `scripts/plan-release.ps1`, `scripts/pack-release.ps1`, `scripts/verify-release.ps1`, `scripts/publish-release.ps1`
- `.github/workflows/release.yml`, `docs/engineering/nuget-publishing.md`, `docs/engineering/versioning.md`
