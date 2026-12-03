---
type: GUIDE
domain: framework
title: "Consume Koan from a local source checkout"
audience: [developers, contributors, framework-authors, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.2.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: checked line by line against build/Koan.SourceConsumer.props and build/Koan.SourceConsumer.targets after the dogfood #49 fix (55705f22b), src/Koan.Core/build/Sylin.Koan.Core.targets, src/Koan.Core/Hosting/Registry/RegistryManifestLoader.cs, and SourceConsumerAndManifestWarningSpec; decision record BUILD-0076
---

# Consume Koan from a local source checkout

When you develop an external application alongside a local `koan-framework` checkout, raw `<ProjectReference>` links miss the NuGet build assets that `Sylin.Koan.Core` (and `Sylin.Koan.Jobs`) ship, because MSBuild never imports a referenced project's `build/` or `buildTransitive/` files. Koan provides `build/Koan.SourceConsumer.props` and `build/Koan.SourceConsumer.targets` so an external repository can switch between a sibling source checkout and published `Sylin.Koan.*` packages with one item type, and get the registry generator, module identity, and composition outputs in source mode. The decision is recorded in [BUILD-0076](../decisions/BUILD-0076-source-consumer-bundle-and-unmanifested-module-warning.md).

## Wire `Koan.SourceConsumer` into your consumer repo

Point `$(KoanRoot)` at the checkout, import `Koan.SourceConsumer.props` during evaluation (for example from `Directory.Build.props`), import `Koan.SourceConsumer.targets` after your project's items (for example from `Directory.Build.targets`), and declare Koan dependencies with `<KoanReference>`:

```xml
<!-- Directory.Build.props (consumer repo root) -->
<Project>
  <PropertyGroup>
    <KoanRoot Condition="'$(KoanRoot)' == ''">$([MSBuild]::EnsureTrailingSlash('$(MSBuildThisFileDirectory)..\koan-framework'))</KoanRoot>
  </PropertyGroup>

  <Import Project="$(KoanRoot)build\Koan.SourceConsumer.props"
          Condition="Exists('$(KoanRoot)build\Koan.SourceConsumer.props')" />
</Project>
```

```xml
<!-- Directory.Build.targets (consumer repo root) -->
<Project>
  <Import Project="$(KoanRoot)build\Koan.SourceConsumer.targets"
          Condition="Exists('$(KoanRoot)build\Koan.SourceConsumer.targets')" />
</Project>
```

Do not condition these imports on `UseLocalKoan`: the targets file is also what turns `<KoanReference>` into package references when `UseLocalKoan=false`. Leave `UseLocalKoan` unset to let the props decide; it becomes `true` when `$(KoanRoot)src\Koan.Core\Koan.Core.csproj` exists and `false` otherwise.

Import the targets after your `<KoanReference>` items. `Directory.Build.targets` is imported after the project body, so that placement is always safe. An import placed inside the project file before the items would see an empty list.

Inside your application or library `.csproj`, declare each Koan project with `<KoanReference>`. The `Include` is the project file's path under `$(KoanRoot)src\`, without the `.csproj` extension:

```xml
<!-- MyApp.csproj -->
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>

  <ItemGroup>
    <KoanReference Include="Koan.Core/Koan.Core" />
    <KoanReference Include="Koan.Data.Core/Koan.Data.Core" />
    <KoanReference Include="Koan.Jobs/Koan.Jobs" />
    <KoanReference Include="Connectors/Data/Sqlite/Koan.Data.Connector.Sqlite" />
  </ItemGroup>
</Project>
```

### Switching between local source (`UseLocalKoan=true`) and NuGet (`UseLocalKoan=false`)

`<KoanReference>` keeps one project definition that works in both modes:

| Mode | Command / setting | Each `<KoanReference Include="X">` becomes |
|---|---|---|
| Local framework checkout | `-p:UseLocalKoan=true`, or automatic when the checkout exists | `<ProjectReference Include="$(KoanRoot)src\X.csproj" />`, plus the source-mode build assets described below |
| Published NuGet packages | `-p:UseLocalKoan=false` | `<PackageReference Include="Sylin.<last segment of X>" Version="$(KoanPackageVersion)" />`; NuGet then imports the packages' own assets (`buildTransitive/Sylin.Koan.Core.targets`, its `tools/` analyzer and activation targets, and `Sylin.Koan.Jobs.targets`) |

- **Package id.** The id is `Sylin.` plus the last path segment, so `Connectors/Data/Sqlite/Koan.Data.Connector.Sqlite` becomes `Sylin.Koan.Data.Connector.Sqlite`. Every packable Koan project uses `Sylin.$(MSBuildProjectName)` as its package id, so this holds for the whole tree. Set the item's `PackageId` metadata to use a different package:

  ```xml
  <KoanReference Include="Koan.Mcp/Koan.Mcp" PackageId="Custom.Override.Mcp" />
  ```

- **Package version.** Every generated `PackageReference` carries `Version="$(KoanPackageVersion)"`, which defaults to the floating `2.*`. Set `KoanPackageVersion` to pin a release. Under Central Package Management, NuGet refuses a `Version` on a `PackageReference` by default, so declare package references yourself in that setup.
- **The bundle lives in the checkout.** On a machine without the checkout the imports are skipped and `<KoanReference>` items do nothing. For package-only builds there, either copy the two bundle files into your repository and point the imports at the copy, or declare `PackageReference` items directly.

Keep `$(KoanRoot)` normalized with a trailing directory separator (as shown with `EnsureTrailingSlash` above) so `$(KoanRoot)build\...` and `-p:KoanRoot=...` overrides always resolve cleanly. The bundle normalizes the value again on import.

## What the bundle wires in source mode

In NuGet consumption, referencing any package built on `Sylin.Koan.Core` imports Core's `buildTransitive` assets. A plain `<ProjectReference>` does **not** carry those assets into the consuming project. When `UseLocalKoan=true`, the bundle supplies the source-mode equivalent:

| Piece | From | Effect |
|---|---|---|
| Registry generator | props: `ProjectReference` to `src/Koan.Core.Registry.Generators/Koan.Core.Registry.Generators.csproj` with `OutputItemType="Analyzer"`, `ReferenceOutputAssembly="false"`, `PrivateAssets="all"` | Generates the assembly's `KoanRegistryModule_<assembly>` `[ModuleInitializer]` registration, compiled `EntityDescriptor` member tables, `EntityOperations<T>`, and `AiWorkRegistry` bindings, and the compile-time `KOAN0xx` checks |
| Module identity | props: `KoanModuleIdentity` (defaults to `$(PackageId)`, else `Sylin.$(MSBuildProjectName)`), `CompilerVisibleProperty` for `PackageId`, `KoanModuleIdentity`, and `IsTestProject`, and `[AssemblyMetadata("KoanModuleIdentity", ...)]` | The generator and the runtime loader agree on the module's identity |
| `KOAN_LOCAL` | props: appended to `DefineConstants` | Lets consumer code use `#if KOAN_LOCAL` for source-only diagnostics |
| Composition outputs | targets: imports `src/Koan.Core/build/Sylin.Koan.Core.targets` | Writes `koan.lock.json` and embeds `koan.modules.manifest` / `koan.references.manifest` for `OutputType=Exe` projects (or `KoanComposition=true`), writes NativeAOT trim roots when `PublishAot` or `PublishTrimmed` is `true`, imports the semantic-activation targets, and holds `MvcEnhancedModelMetadataSupport=true` |
| `.Job` without a `using` | targets: `_KoanAddSourceJobsImplicitUsings` | When `ImplicitUsings` is on and a `<KoanReference>` names `Koan.Jobs/Koan.Jobs`, adds `global using Koan.Data.Core.Model;` (the `Sylin.Koan.Jobs.targets` twin, see [JOBS-0012](../decisions/JOBS-0012-jobs-configuration-background-toggle-and-read-only-web-boot.md)) |

If a source consumer builds without the bundle, the application still boots: `RegistryManifestLoader` (`src/Koan.Core/Hosting/Registry/RegistryManifestLoader.cs`) registers the modules it finds by runtime reflection. For each assembly that defines a `KoanModule`, has no generated `KoanRegistryModule_*` type, is not marked `[AssemblyMetadata("Koan.SkipRuntimeModuleDiscovery", "true")]`, and whose module was not already registered, it logs one boot warning (`registry.manifest.fallback`) naming the assembly and pointing at `Sylin.Koan.Core` or `$(KoanRoot)build\Koan.SourceConsumer.props`. Treat that warning as a build defect: the reflection path is not what a package or NativeAOT build runs.

Known gaps between the two modes (see BUILD-0076): in source mode a project's module identity defaults to `Sylin.<ProjectName>` while the package path uses the assembly name; the Jobs global using needs a direct `Koan.Jobs/Koan.Jobs` item; and the in-repo Identity plus Tenancy bridge is not applied. Set `KoanModuleIdentity` (or `PackageId`) before the props import if your module identity matters.

## Keep `.sln` files clean on .NET 10 SDK (`--include-references false`)

On the .NET 10 SDK, `dotnet sln add` defaults to `--include-references true`. When a project carries `<ProjectReference>` links into `$(KoanRoot)src\...`, running `dotnet sln add` without disabling reference traversal pulls dozens of transitive `koan-framework` projects into your consumer solution file.

Always pass `--include-references false` when adding consumer projects to a solution:

```powershell
dotnet sln add app/MyApp/MyApp.csproj --include-references false
```

MSBuild still builds the referenced Koan projects across `<ProjectReference>` edges when `UseLocalKoan=true`, while your `.sln` / `.slnx` stays limited to the repositories and projects your application actually owns—and continues to load cleanly when you switch to `-p:UseLocalKoan=false`.

## Avoid concurrent MSBuild `obj/` file-lock collisions

When `UseLocalKoan=true`, building your consumer application compiles the referenced projects inside `$(KoanRoot)src\...` and writes into that checkout's `obj/` and `bin/` directories. Running `dotnet build` or `dotnet test` in `koan-framework` at the same time as an external consumer build (or running two concurrent consumer builds against the same `$(KoanRoot)`) causes MSBuild file-lock errors and mixed intermediate outputs (see [Durable working memory](../MEMORY.md)).

Use either of two isolation patterns when framework and application work happen in parallel:

### Option A: Give the consumer its own linked `git worktree`

Create a dedicated, short-path worktree of `koan-framework` for the consumer repo (kept distinct from the worktree where you edit or test the framework itself):

```powershell
# From your main koan-framework checkout (use a short path on Windows to stay well under path limits)
git worktree add ..\koan-consumer-wt main
```

Point the consumer build at that worktree via `-p:KoanRoot`:

```powershell
dotnet build app/MyApp/MyApp.csproj -p:KoanRoot=C:\repo\koan-consumer-wt\
```

### Option B: Pass `-p:KoanRoot=...` to an isolated snapshot checkout

For CI pipelines or background verification runs that must not contend with an interactive checkout, pass an explicit `-p:KoanRoot=<snapshot-path>\` override on the command line (note the trailing separator) and serialize builds that share any single `$(KoanRoot)` directory.

## See also

- [BUILD-0076](../decisions/BUILD-0076-source-consumer-bundle-and-unmanifested-module-warning.md) — why the bundle exists, the `#49` evaluation fix, and known limits
- [Composition Lockfile How-To](composition-lockfile.md) — build-time `koan.lock.json` and `UseKoanSource` repository rules
- [MSBuild, NuGet, and NativeAOT debugging notes](../engineering/msbuild-nuget-debugging-notes.md) — inspecting MSBuild import order with `dotnet msbuild -preprocess`
- [Durable working memory](../MEMORY.md) — repository build-concurrency and worktree rules
