---
id: BUILD-0076
slug: source-consumer-bundle-and-unmanifested-module-warning
type: ARCHITECTURE
domain: engineering
audience: [developers, contributors, framework-authors, ai-agents]
status: current
date: 2026-12-02
last_updated: 2026-12-02
framework_version: v2.2.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: accepted decision record for Koan v2.2 Track V5 (WP-V5a, WP-V5b; Frontier dogfood #4, #21) and the dogfood #49 fix, recorded retroactively; anchors verified by reading commits 7ad4d3443 and 55705f22b and the tree at c7a7972f2
title: Ship a Koan.SourceConsumer MSBuild bundle with a KoanReference item, and warn when a KoanModule is discovered without the registry generator
related:
  - BUILD-0075
  - CORE-0072
  - ARCH-0093
  - JOBS-0012
---

# BUILD-0076: Ship a `Koan.SourceConsumer` MSBuild bundle with a `<KoanReference>` item, and warn when a `KoanModule` is discovered without the registry generator

> **Status: accepted on 2026-12-02** for Koan v2.2 Track V5 (`WP-V5a`, `WP-V5b`), resolving Frontier dogfood
> items `#4` and `#21`, with the evaluation fix for `#49`.
> Recorded retroactively: the code shipped in commits `7ad4d3443` and `55705f22b` without a decision record.

## Context

Koan's build behavior reaches an application through NuGet build assets.
`Sylin.Koan.Core` packs `buildTransitive/Sylin.Koan.Core.targets`,
`buildTransitive/tools/Sylin.Koan.SemanticActivation.targets`, and
`buildTransitive/tools/Koan.Core.Registry.Generators.dll`; `Sylin.Koan.Jobs` packs
`Sylin.Koan.Jobs.targets` under `build/` and `buildTransitive/` (JOBS-0012). NuGet imports these into every
project that references the packages, directly or transitively.

An external application developed against a local `koan-framework` checkout uses `<ProjectReference>`
instead, and MSBuild never imports a referenced project's `build/` or `buildTransitive/` files across a
`ProjectReference`. Inside this repository `Directory.Build.props` and `Directory.Build.targets` make up the
difference (the `UseKoanSource` policy). An outside repository has neither, so (`#4`):

1. `Koan.Core.Registry.Generators` never runs on the consumer assembly: no generated
   `KoanRegistryModule_<assembly>` `[ModuleInitializer]`, no compiled `EntityShape<T>` or `AiWorkRegistry`
   bindings, and no `KOAN0xx` compile-time checks;
2. `KoanModuleIdentity` is neither exposed to the generator nor stamped as `[AssemblyMetadata]`;
3. `Sylin.Koan.Core.targets` does not run, so there is no `koan.lock.json`, no embedded
   `koan.modules.manifest` / `koan.references.manifest`, and no NativeAOT trim roots;
4. switching between the checkout and published packages means editing every project file.

At runtime the missing generator fails quietly (`#21`). `RegistryManifestLoader.PopulateFromAssembly` falls
back to reflection and registers the module anyway, so the app works on a JIT developer machine and differs
from the package build in ways nobody is told about.

## Decision

### 1. `build/Koan.SourceConsumer.props`

Import it during evaluation (for example from the consumer's `Directory.Build.props`). It:

- defaults `KoanRoot` to the bundle's parent directory and normalizes it to a full path with a trailing
  separator;
- sets `UseLocalKoan` to `true` when `$(KoanRoot)src\Koan.Core\Koan.Core.csproj` exists, else `false`,
  unless the caller set it;
- defaults `KoanPackageVersion` to `2.*`;
- declares `<KoanReference>` with an empty `PackageId` item definition;
- in local mode only: appends `KOAN_LOCAL` to `DefineConstants`; defaults `KoanModuleIdentity` to
  `$(PackageId)` or `Sylin.$(MSBuildProjectName)`; exposes `PackageId`, `KoanModuleIdentity`, and
  `IsTestProject` as `CompilerVisibleProperty`; stamps `[AssemblyMetadata("KoanModuleIdentity", ...)]`;
  and adds `src\Koan.Core.Registry.Generators\Koan.Core.Registry.Generators.csproj` as a
  `ProjectReference` with `OutputItemType="Analyzer"`, `ReferenceOutputAssembly="false"`, and
  `PrivateAssets="all"`.

### 2. `build/Koan.SourceConsumer.targets` and the `<KoanReference>` item

Import it after the project's items (for example from the consumer's `Directory.Build.targets`). It repeats
the property defaults so it can stand alone, then maps each item:

```xml
<KoanReference Include="Koan.Data.Core/Koan.Data.Core" />
<KoanReference Include="Connectors/Data/Sqlite/Koan.Data.Connector.Sqlite" />
<KoanReference Include="Koan.Mcp/Koan.Mcp" PackageId="Custom.Override.Mcp" />
```

| Mode | Each `<KoanReference Include="X">` becomes |
|---|---|
| `UseLocalKoan=true` | `<ProjectReference Include="$(KoanRoot)src\X.csproj" />` |
| `UseLocalKoan=false` | `<PackageReference Include="Sylin.<last path segment of X>" Version="$(KoanPackageVersion)" />`, or `Include="%(PackageId)"` when the item sets `PackageId` |

The package id comes from `%(Filename)%(Extension)` of the item, which for `Koan.Data.Connector.Sqlite`
is the whole last segment. It is correct because the root `Directory.Build.props` gives every packable
project `PackageId = Sylin.$(MSBuildProjectName)` and no project overrides it.

In local mode it also imports `src\Koan.Core\build\Sylin.Koan.Core.targets` (composition lockfile, embedded
module and reference manifests, trim roots, semantic-activation targets, the
`MvcEnhancedModelMetadataSupport` hold), and runs `_KoanAddSourceJobsImplicitUsings` before
`GenerateGlobalUsings` and `CoreCompile`. When `ImplicitUsings` is on and a `<KoanReference>` names
`Koan.Jobs/Koan.Jobs`, that target adds `<Using Include="Koan.Data.Core.Model" />`, the source-mode twin of
`Sylin.Koan.Jobs.targets`.

### 3. The `#49` evaluation fix

The first version used target-time constructs in evaluation-time XML:
`<PackageReference Include="%(KoanReference.PackageId)" Condition="'%(KoanReference.PackageId)' != ''">`,
an item `Condition="'%(Identity)' == 'Koan.Jobs/Koan.Jobs'"`, and an `<Import>` whose condition expanded
`@(KoanReference)`. Metadata batching (`%(...)`) exists only while a target executes, and imports are
resolved in the property pass, before any item exists. A consumer's `dotnet build` or
`dotnet msbuild -getItem` therefore failed while the project was being evaluated, which is the static
metadata evaluation error `#49` names. The fix keeps evaluation to forms MSBuild allows there:

- item transforms with item functions:
  `@(KoanReference->WithMetadataValue('PackageId', '')->'Sylin.%(Filename)%(Extension)')` and
  `@(KoanReference->HasMetadata('PackageId')->'%(PackageId)')` (`HasMetadata` matches only a non-empty value);
- the `ItemDefinitionGroup` in the props, which gives every item an empty `PackageId` so
  `WithMetadataValue('PackageId', '')` selects the items that did not set one;
- the Jobs global using moved into a real target, where `@(KoanReference)` is populated.

### 4. Runtime fallback, now with one warning per assembly (`#21`)

`RegistryManifestLoader.PopulateFromAssembly` keeps its reflection fallback, because a working app is
better than a refused boot during source development. It now detects the case and says so. An assembly
counts as unmanifested when:

- it does not carry `[AssemblyMetadata("Koan.SkipRuntimeModuleDiscovery", "true")]`;
- it contains no generated type whose name contains `KoanRegistryModule_` in namespace
  `Koan.Core.Hosting.Registry`;
- a non-abstract `KoanModule` it defines is not already in `KoanRegistry`.

The loader emits `KoanLog.BootWarning` with code `registry.manifest.fallback`, naming the assembly and
pointing at `Sylin.Koan.Core` or `$(KoanRoot)build\Koan.SourceConsumer.props`. A static
`ConcurrentDictionary<Assembly, byte>` holds it to once per assembly per process. When no logger and no test
sink exist it writes `[K:BOOT] warn|registry.manifest.fallback|...` to Koan's diagnostics stream.

## Consequences

- **Positive:** An external repository references Koan from source or from NuGet with one item type and one
  property, and its assemblies get the generator, module identity, and composition outputs the package path
  gives.
- **Positive:** A missing generator is visible at boot instead of being discovered as a NativeAOT or
  trimming failure later.
- **Neutral:** The bundle is opt-in. Nothing inside this repository imports it; in-repo projects keep the
  `UseKoanSource` path in the root `Directory.Build.*` files.
- **Negative / Boundary:** The bundle lives in the checkout. A machine without the checkout cannot import
  it, so package-only builds need either the checkout present or the two files vendored into the consumer.

## Evidence

- `tests/Suites/Core/Koan.Core.Tests/Specs/SourceConsumerAndManifestWarningSpec.cs`
  - the props and targets declare the expected properties, analyzer reference, `ProjectReference`
    transform, `Sylin.%(Filename)` package transform, and `_KoanAddSourceJobsImplicitUsings`;
  - `SourceConsumerPropsAndTargetsEvaluateCleanlyUnderMsBuildInBothModes` writes a consumer project, runs
    `dotnet msbuild -getItem` with `UseLocalKoan=true` and `false`, and checks the resolved
    `ProjectReference` and `PackageReference` items, including the `PackageId` override (the `#49` regression);
  - `PopulateFromAssemblyWarnsOncePerUnmanifestedModuleAssembly` and
    `PopulateFromAssemblyDoesNotWarnWhenRuntimeDiscoveryIsSkipped` compile a module assembly with Roslyn and
    check the single warning and the opt-out.
- Guide: [Consume Koan from a local source checkout](../guides/source-consumption.md).

## Known limits and follow-ups

- **Dead import (Low).** The props import `src\Koan.Core\build\Sylin.Koan.Core.props` when it exists. No
  such file is in the tree, and `Sylin.Koan.Core` packs no `.props`, so the import never runs.
- **Module identity differs between source and package mode (Medium).** In local mode the props default
  `KoanModuleIdentity` to `Sylin.$(MSBuildProjectName)` unless `PackageId` or `KoanModuleIdentity` is set
  before the import. A consumer project normally has no `PackageId` at that point, so its identity becomes
  `Sylin.MyApp`. Through NuGet, `Sylin.Koan.Core.targets` falls back to `$(AssemblyName)` (`MyApp`). The
  source path therefore stamps a different identity and brands a third-party assembly with the `Sylin.`
  prefix, against the rule that identity derives from standard package or assembly identity.
- **No capability bridges.** The root `Directory.Build.targets` injects `Koan.Identity.Tenancy` when a
  source application references both Identity and Tenancy (`_KoanInjectCapabilityBridges`); the bundle does
  not. Package-mode equivalence was not verified.
- **The Jobs global using needs a direct `Koan.Jobs/Koan.Jobs` item** in source mode. A project that
  reaches Jobs transitively (for example through `Koan.Data.AI`) gets the using from NuGet's
  `buildTransitive` asset in package mode but not in source mode.
- **Package mode floats.** `Version="$(KoanPackageVersion)"` defaults to `2.*` and is written on every
  `PackageReference`; a consumer using Central Package Management must override or drop it (NuGet refuses
  a `Version` on `PackageReference` under CPM by default).
- **The analyzer reference goes to every project** that imports the props, including projects with no Koan
  reference, when the props are imported from `Directory.Build.props`.
- **`Koan.SkipRuntimeModuleDiscovery` is not emitted by the generator.** It is a manual opt-out (one test
  project sets it). The generator's own marker is the `KoanRegistryModule_*` type, and that is what the
  loader checks.
- **Spec scope.** The warning spec calls `PopulateFromAssemblyCore` directly; no spec boots a real host from
  a source-consumer project.
