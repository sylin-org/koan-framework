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
  scope: Koan.SourceConsumer MSBuild props/targets, KoanReference switching, analyzer and identity parity, dotnet sln --include-references false, and parallel build isolation
---

# Consume Koan from a local source checkout

When you develop an external application alongside a local `koan-framework` checkout, raw `<ProjectReference>` links miss the NuGet `buildTransitive` assets that `Sylin.Koan.Core` ships. Koan provides `build/Koan.SourceConsumer.props` and `build/Koan.SourceConsumer.targets` so an external repository can switch cleanly between a sibling source checkout and published `Sylin.Koan.*` packages with full Roslyn generator, module-identity, and composition parity.

## Wire `Koan.SourceConsumer` into your consumer repo

Set `$(KoanRoot)` and `$(UseLocalKoan)`, import `Koan.SourceConsumer.props` at evaluation time (for example in `Directory.Build.props`), import `Koan.SourceConsumer.targets` after the SDK targets (for example in `Directory.Build.targets`), and declare Koan dependencies with `<KoanReference>`:

```xml
<!-- Directory.Build.props (consumer repo root) -->
<Project>
  <PropertyGroup>
    <KoanRoot Condition="'$(KoanRoot)' == ''">$([MSBuild]::EnsureTrailingSlash('$(MSBuildThisFileDirectory)..\koan-framework'))</KoanRoot>
    <UseLocalKoan Condition="'$(UseLocalKoan)' == ''">true</UseLocalKoan>
  </PropertyGroup>

  <Import Project="$(KoanRoot)build\Koan.SourceConsumer.props"
          Condition="'$(UseLocalKoan)' == 'true' and Exists('$(KoanRoot)build\Koan.SourceConsumer.props')" />
</Project>
```

```xml
<!-- Directory.Build.targets (consumer repo root) -->
<Project>
  <Import Project="$(KoanRoot)build\Koan.SourceConsumer.targets"
          Condition="'$(UseLocalKoan)' == 'true' and Exists('$(KoanRoot)build\Koan.SourceConsumer.targets')" />
</Project>
```

Inside your application or library `.csproj`, declare each Koan capability using `<KoanReference>` with its `src/` relative path segment (`<ProjectFolder>/<AssemblyName>`):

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
    <KoanReference Include="Connectors/Data/Sqlite/Koan.Data.Connector.Sqlite" />
  </ItemGroup>
</Project>
```

### Switching between local source (`UseLocalKoan=true`) and NuGet (`UseLocalKoan=false`)

`<KoanReference>` keeps one project definition that works in both modes:

| Mode | Command / setting | Resolution |
|---|---|---|
| Local framework checkout | `-p:UseLocalKoan=true` (default above) | Resolves `<KoanReference>` items to `<ProjectReference>` paths under `$(KoanRoot)src\...` and wires `Koan.SourceConsumer` build assets. |
| Published NuGet packages | `-p:UseLocalKoan=false` | Falls back to published `Sylin.Koan.*` `<PackageReference>` items and receives `buildTransitive/Sylin.Koan.Core.props` and `buildTransitive/Sylin.Koan.Core.targets` from NuGet. |

Keep `$(KoanRoot)` normalized with a trailing directory separator (as shown with `EnsureTrailingSlash` above) so `$(KoanRoot)build\...` and `-p:KoanRoot=...` overrides always resolve cleanly.

## Why `Koan.SourceConsumer.props` attaches the generator and stamps `KoanModuleIdentity`

In NuGet consumption, referencing any package built on `Sylin.Koan.Core` automatically imports `Sylin.Koan.Core`'s `buildTransitive` assets. In MSBuild, a plain `<ProjectReference>` does **not** flow package `buildTransitive` props or targets into the consuming project.

Without those assets, three things diverge in an external source consumer:

1. **No compile-time registry generation.** `Koan.Core.Registry.Generators` (`src/Koan.Core.Registry.Generators/Koan.Core.Registry.Generators.csproj`) does not run on the consumer assembly, so `[ModuleInitializer]` registration, `EntityShape<T>`, `AiWorkRegistry`, compile-time analyzer diagnostics, and `[AssemblyMetadata("Koan.SkipRuntimeModuleDiscovery", "true")]` are absent.
2. **Runtime reflection fallback and boot warnings.** At startup, `RegistryManifestLoader` (`src/Koan.Core/Hosting/Registry/RegistryManifestLoader.cs`) detects any `KoanModule` in an assembly lacking `Koan.SkipRuntimeModuleDiscovery=true`, falls back to runtime reflection (`PopulateFromAssembly`), and emits a once-per-assembly `KoanLog` boot warning pointing to `Sylin.Koan.Core` / `build/Koan.SourceConsumer.targets`.
3. **Missing `KoanModuleIdentity` and composition outputs.** `KoanModuleIdentity` (exposed to Roslyn via `<CompilerVisibleProperty Include="KoanModuleIdentity" />` and stamped as `[AssemblyMetadata("KoanModuleIdentity", ...)]`) ensures the compile-time generator and runtime loader agree on module identity, while `src/Koan.Core/build/Sylin.Koan.Core.targets` writes `koan.lock.json`, embeds `koan.modules.manifest` / `koan.references.manifest`, and generates NativeAOT trim roots (`PublishAot=true`).

`Koan.SourceConsumer.props` and `Koan.SourceConsumer.targets` bridge those exact assets from `$(KoanRoot)` into external projects so local source builds match published `Sylin.Koan.*` behavior.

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

- [Composition Lockfile How-To](composition-lockfile.md) — build-time `koan.lock.json` and `UseKoanSource` repository rules
- [MSBuild, NuGet, and NativeAOT debugging notes](../engineering/msbuild-nuget-debugging-notes.md) — inspecting MSBuild import order with `dotnet msbuild -preprocess`
- [Durable working memory](../MEMORY.md) — repository build-concurrency and worktree rules
