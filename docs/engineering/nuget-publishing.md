---
type: ENGINEERING
domain: framework
title: "Release playbook"
audience: [maintainers, release-engineers, ai-agents]
status: current
last_updated: 2026-11-27
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-27
  status: reviewed
  scope: stateless NuGet-provenance release pipeline (BUILD-0075)
---

# Release playbook

`main` is the published state. Pushing or merging into `main` runs the **Release** workflow, which
computes each package's version statelessly from what already exists on `nuget.org` plus the Git DAG
— shipping what changed and leaving unchanged packages untouched.

## The one rule

**You never set or stamp a version.** Root `version.json` holds only the shared compatibility train
(`"version": "2.0"`). During a release, `Koan.Packaging plan-release` queries `nuget.org` for each
package's latest `2.0.*` version and its `<repository commit="..." />` stamp, diffs `publishedCommit..HEAD`,
propagates bumps across the topological dependency DAG once, and generates `package-versions.g.props`
for MSBuild.

A push to `main` that changed no packable source produces `publish=0` and is a green no-op.

## Prerequisites

- **NuGet OIDC (preferred)** via `vars.NUGET_USER` + NuGet Trusted Publishing policy on `release.yml`
  under environment `nuget-production`, **or** fallback secret `NUGET_API_KEY`. Only the isolated
  `publish` job receives credentials.
- `main` is moved by fast-forward to the `dev` commit that `contract-nightly` tested. The release refuses to
  start without a green `contract-nightly` run from the last 72 hours that tested a commit the release contains
  (an ancestor of the released `HEAD`), so a merge commit that was never tested does not release.

## Release or dry-run

- **Automatic release:** merge to `main`.
- **Dry-run (plan, build, pack, and clean-room verify without pushing):** run **Release** via
  `workflow_dispatch` with `dry_run=true`.

Never publish from a workstation.

## Know what will ship, before pushing

Compute the exact plan locally — queries `nuget.org` read-only and touches no source files:

```powershell
dotnet run --project tools/Koan.Packaging -- inventory --output artifacts/release/inventory.json
./scripts/plan-release.ps1 `
  -InventoryPath artifacts/release/inventory.json `
  -OutputPath artifacts/release/release-plan.json `
  -PropsPath artifacts/release/package-versions.g.props `
  -MarkdownPath artifacts/release/release-summary.md
```

Pass `-Offline` to simulate an empty NuGet feed (`2.0.0` across all packages). Each line reports:

```text
PLAN|Sylin.Koan.AI.Connector.ComfyUi|2.0.1|new|source-changed
RELEASE-PLAN|train=2.0|inventory=100|publish=1
```

## What the workflow does

| Step | Script | Proves | Marker |
|---|---|---|---|
| Plan | `plan-release.ps1` | queries NuGet `.nuspec` provenance, diffs Git DAG, emits `release-plan.json` + `package-versions.g.props` + Markdown summary | `RELEASE-PLAN\|train=…\|publish=N` |
| Pack | `pack-release.ps1` | builds `Koan.sln` once with `KoanReleaseVersionsProps`, packs only changed packages (`--no-build` for solution libraries) | `PACK\|PACKED\|N` |
| Prove | `verify-release.ps1` | package-only consumer (`tests/PackageConsumers/AppJson`) restores from staged feed **plus** `nuget.org`, builds, runs; verifies `Sylin.Koan.Templates` with `dotnet new install` + `dotnet new koan-web` when staged | `VERIFY\|OK\|composed=…\|staged=…` |
| Publish | `publish-release.ps1` | pushes `.nupkg` + `.snupkg` in dependency order with `--skip-duplicate` and transient retry; tags and creates a GitHub Release | `PUBLISH\|DONE\|N` |

The `publish` job runs separately with `environment: nuget-production` so credentials never exist
where code compiled. If a push fails partway through, re-running against the partial NuGet state
self-heals automatically: pushed packages see `publish=false` and lagging dependents advance once.

## Adding a new package

Place the packable `.csproj` under `src/`, `packaging/`, or top-level `templates/`. Do **not** add a
per-project `version.json` or `dependency-versions.json` (`RepositoryInspector` rejects them). The
package inherits train `2.0` from root `version.json`, starts at `2.0.0` on first release, and
receives automatic `<KoanPublishedBaselineVersion>` API compatibility checking on subsequent releases.

## API compatibility baseline (`BUILD-0073` & `BUILD-0075`)

`KoanHasPublishedBaseline` in `Directory.Build.targets` stays `false` for fast local builds. At
release pack time, `package-versions.g.props` sets `<KoanPublishedBaselineVersion>` automatically to
each assembly package's latest `2.0.*` version already published on `nuget.org` (leaving it empty
for initial `2.0.0` publications). SDK `EnablePackageValidation` activates per package automatically
with no manual post-announcement flag flip.

To generate a deliberate suppression if an exception is ever approved:

```powershell
dotnet pack Koan.sln -c Release -p:KoanReleaseVersionsProps=artifacts/release/package-versions.g.props -p:ApiCompatGenerateSuppressionFile=true
```

## Moving the compatibility line (`2.0` -> `2.1` or `3.0`)

Update `"version"` in the single root `version.json` and `<KoanReleaseTrain>` in `Directory.Build.props`
and `templates/Directory.Build.props`, then update `KoanTrainBaselineVersion` in `Directory.Build.targets`.
There are no per-project `version.json` files to update.

## Never

- Never hand-edit a package version, set `<Version>` in a project `.csproj`, or commit per-project `version.json` files.
- Never publish from a workstation.
- Never move or reuse a published package version — always fix forward.

See [Package versioning](versioning.md), [Packaging](packaging.md),
[ARCH-0125](../decisions/ARCH-0125-per-project-package-versions.md), and
[BUILD-0075](../decisions/BUILD-0075-stateless-provenance-per-package-releases.md).
