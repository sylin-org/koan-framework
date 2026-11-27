# Koan.Packaging technical contract

## Boundary

The tool is a read-only repository inspector, release planner, and package-contract boundary. It
owns evaluated package discovery, stateless NuGet-provenance planning, structural package quality
reporting, product-surface compilation, and generated-surface drift verification.

`RepositoryInspector` asks MSBuild for packability, package metadata, `ProjectReference` items,
and `$(KoanReleaseTrain)`. It rejects missing or malformed package identity, requires the single root
`version.json`, and rejects any per-project `version.json` file ([BUILD-0075](../../docs/decisions/BUILD-0075-stateless-provenance-per-package-releases.md)).

`PackageGraph`, `ReleasePlanner`, `PackageQualityCompiler`, and `ProductSurfaceCompiler` consume that
evaluated snapshot without mutating source, Git state, or registries.

## Commands

- `inventory [--output PATH]`
- `plan-release [--inventory PATH] [--output PATH] [--props PATH] [--markdown PATH] [--head-sha SHA] [--offline]`
- `quality [--output PATH] [--markdown PATH]`
- `product-surface [--output PATH] [--markdown PATH] [--check]`

`product-surface --check` compiles the current claims and evaluated package graph, then compares the
checked-in Markdown projection without writing it. `plan-release` emits `release-plan.json`, an
optional MSBuild `package-versions.g.props` version/baseline assignment file, and an optional
Markdown release receipt.

Release compilation (`dotnet build` / `dotnet pack --no-build`), package-only consumer probes,
staging, NuGet push, and GitHub Releases live in `scripts/*-release.ps1` and `.github/workflows/release.yml`.
