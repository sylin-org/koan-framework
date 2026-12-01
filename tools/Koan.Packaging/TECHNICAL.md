# Koan.Packaging technical contract

## Boundary

The tool is a read-only repository inspector, release planner, and package-contract boundary. It
owns evaluated package discovery, stateless NuGet-provenance planning, structural package quality
reporting, product-surface compilation, outcome-manifest compilation, and generated-surface drift
verification.

`RepositoryInspector` asks MSBuild for packability, package metadata, `ProjectReference` items,
and `$(KoanReleaseTrain)`. It rejects missing or malformed package identity, requires the single root
`version.json`, and rejects any per-project `version.json` file ([BUILD-0075](../../docs/decisions/BUILD-0075-stateless-provenance-per-package-releases.md)).

`PackageGraph`, `ReleasePlanner`, `PackageQualityCompiler`, `ProductSurfaceCompiler`, and
`OutcomeManifestCompiler` consume that
evaluated snapshot without mutating source, Git state, or registries.

## Commands

- `inventory [--output PATH]`
- `plan-release [--inventory PATH] [--output PATH] [--props PATH] [--markdown PATH] [--head-sha SHA] [--offline]`
- `quality [--output PATH] [--markdown PATH]`
- `product-surface [--output PATH] [--markdown PATH] [--check]`
- `outcomes [--output PATH] [--check]`

`product-surface --check` compiles the current claims and evaluated package graph, then compares the
checked-in Markdown projection without writing it. `plan-release` emits `release-plan.json`, an
optional MSBuild `package-versions.g.props` version/baseline assignment file, and an optional
Markdown release receipt.

## Outcome manifest

`outcomes` compiles `docs/reference/outcomes.json` (schema 1). Inputs:

- `product/outcome-intents.json` (hand-authored): ordered intents, each with an `id`, `title`, one
  plain-English `need` sentence, and its `recipes`.
- `docs/recipes/*.md` except `index.md`: the frontmatter keys `recipe`, `title`, `domain`, `gets_you`,
  `works_if`, `costs`, and the `ingredients` list of `"role | provides | packages"` strings.
  `RecipeFrontmatterParser` reads only this constrained YAML subset (single-line scalars, quoted or
  plain, and the quoted ingredient list); nested blocks under other keys are skipped.
- `product/claims.json`: each recipe lists the claims that cite any of its packages.

Ingredient roles are `one`, `one-or-more`, `optional`, or free text. The packages field is `A`
(`combine: single`), `A, B, C` (`any`: one alternative), `A + B` (`all`: together), or free text
(`any`, the full text kept as `note`, cited `Sylin.Koan.*` ids extracted). Every cited id must be a
packable package in the evaluated inventory. Each recipe id equals its file name and belongs to
exactly one intent; every intent recipe exists; the `Outcome Quick-Router` section of
`docs/reference/capability-map.md` links every recipe (`../recipes/<id>.md`) exactly once. All
violations are reported together.

Per intent, `defaultStack` is the first alternative (or every package of an `all` ingredient) of each
required (`one` / `one-or-more`) ingredient; `additionalEngines` is the remaining alternatives plus
optional-ingredient packages, minus the default stack. Per recipe, `install` is one
`dotnet add package` line per required ingredient (all packages for `all`), deduplicated in
ingredient order.

Output is deterministic: intents in file order, recipes by intent then intent order, unordered sets
sorted ordinally, LF line endings, two-space indentation, a trailing newline, no timestamps or commit
ids. `outcomes --check` regenerates in memory and fails when the checked-in file differs (line endings
normalized, so an autocrlf checkout is not stale) or any validation error exists. Koan.Web.Admin embeds
the generated file for the Studio Capabilities & Needs tab.

Release compilation (`dotnet build` / `dotnet pack --no-build`), package-only consumer probes,
staging, NuGet push, and GitHub Releases live in `scripts/*-release.ps1` and `.github/workflows/release.yml`.
