---
type: ENGINEERING
domain: engineering
title: "NuGet packaging policy"
audience: [developers, maintainers, ai-agents]
status: current
last_updated: 2026-11-27
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-27
  status: reviewed
  scope: stateless provenance packaging policy (BUILD-0075)
---

# NuGet packaging policy

## Package contract

One packable SDK project owns one package ID. Standard MSBuild and NuGet metadata describe the
artifact; root `version.json` sets the train and `ReleasePlanner` computes per-package release versions
statelessly from NuGet `.nuspec` provenance (`KoanReleaseVersionsProps`).

Every packable project under `src/`, `packaging/`, or the top level of `templates/` must:

- evaluate one unambiguous `PackageId`;
- provide useful package metadata and its README;
- express internal package dependencies as `ProjectReference` items;
- use `IncludeBuildOutput=false` when it is dependency- or content-only; and
- set `IsPackable=false` when it is an application, sample, fixture, or internal tool.

`build/compat-ranges.targets` converts internal dependencies to the bounded next-breaking-line range.
Do not add a nuspec, local version file, or dependency-version map when an SDK project can express the
same package.

## Release inventory

The packaging tool evaluates every active project and includes every unambiguous `IsPackable=true`
project in the train. That evaluated inventory currently contains 100 packages. Code under
`shelved/` and projects with `IsPackable=false` are excluded.

`product/claims.json` documents capability maturity, guarantees, and evidence. It does not select
which packages ship. The generated product surface is a reviewable projection of the evaluated
inventory, not another release manifest.

Inspect the package graph and generated projection locally:

```powershell
dotnet run --project tools/Koan.Packaging -- inventory
dotnet run --project tools/Koan.Packaging -- quality
dotnet run --project tools/Koan.Packaging -- product-surface --check
```

## Release proof

Pushing to `main` (or manually triggering `Release`) starts the workflow. `scripts/plan-release.ps1`
computes every project's next version statelessly from `nuget.org` `.nuspec` provenance and the Git
DAG; `scripts/pack-release.ps1` builds once with `KoanReleaseVersionsProps` and packs changed
packages with `--no-build`; `scripts/verify-release.ps1` restores and runs `tests/PackageConsumers/AppJson`
against the staged feed plus `nuget.org` (plus template smoke validation); `scripts/publish-release.ps1`
pushes the planned set from a separate credentialed job.

Dependency-only bundles and templates follow the same inventory, planning, and verification path as
assembly packages. Content-only packages do not receive an assembly API baseline.

See [Versioning](versioning.md), [NuGet publishing](nuget-publishing.md),
[ARCH-0125](../decisions/ARCH-0125-per-project-package-versions.md), and
[BUILD-0075](../decisions/BUILD-0075-stateless-provenance-per-package-releases.md).
