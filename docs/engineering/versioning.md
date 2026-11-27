---
type: ENGINEERING
domain: framework
title: "Package versioning"
audience: [maintainers, release-engineers]
status: current
last_updated: 2026-11-27
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-27
  status: reviewed
  scope: stateless NuGet-provenance versioning model (BUILD-0075)
---

# Package versioning

Only the repository root `version.json` defines the shared compatibility train (`2.0`). Individual
packages own independent `2.0.<patch>` versions on `nuget.org` without per-project `version.json` or
`dependency-versions.json` files in Git ([BUILD-0075](../decisions/BUILD-0075-stateless-provenance-per-package-releases.md)).

Local builds default `$(Version)` to `$(KoanReleaseTrain).0` (`2.0.0`) in `Directory.Build.props`
and `templates/Directory.Build.props`.

## How release versions advance

At release time, `Koan.Packaging plan-release` inspects `nuget.org` and the Git DAG:

1. Queries each package's highest `2.0.<patch>` version on NuGet and reads `<repository commit="..." />`
   from its `.nuspec`.
2. Diffs `publishedCommit..HEAD` in Git once per unique commit.
3. Advances any package touched directly, touched via a shared build input, or whose direct
   `ProjectReference` dependency is publishing or already published ahead of it.

| Change | Effect |
|---|---|
| A file inside the project directory | that package + its topological dependents advance (`patch + 1`) |
| `src/Koan.Core.Registry.Generators/` | `Sylin.Koan.Core` + its topological dependents advance |
| `Directory.Build.props` / `.targets`, `Directory.Packages.props`, `global.json`, `version.json`, `build/` | every package advances |
| Docs, samples, tests, skills, evals | nothing advances |

## Adding a project

Place the packable project under `src/`, `packaging/`, or top-level `templates/`. Do not add a
per-project `version.json`; `RepositoryInspector` enforces single-root train ownership.

## Previewing a release plan locally

```powershell
./scripts/plan-release.ps1 `
  -OutputPath artifacts/release/release-plan.json `
  -MarkdownPath artifacts/release/release-summary.md
```

## Compatibility

Internal Koan dependencies are bounded to the next breaking line by `build/compat-ranges.targets`:
every `2.x` reference emits `[2.x.y, 3.0.0)`, turning incompatible major mixes into immediate NuGet
restore errors. When an assembly package already has a `2.0.*` release on `nuget.org`,
`package-versions.g.props` emits `<KoanPublishedBaselineVersion>` so SDK API compatibility
validation checks against that exact published package automatically.

See [NuGet publishing](nuget-publishing.md),
[ARCH-0125](../decisions/ARCH-0125-per-project-package-versions.md), and
[BUILD-0075](../decisions/BUILD-0075-stateless-provenance-per-package-releases.md).
