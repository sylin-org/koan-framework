---
type: GUIDE
domain: orchestration
title: "Publishing a Koan app with NativeAOT"
audience: [developers, architects]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: verified
  scope: win-x64 publish and run of GardenCoop Chapter 1 (SQLite + Web) and of AotRelational against SQLite, PostgreSQL, CockroachDB, MySQL and SQL Server containers
related_guides:
  - composition-lockfile.md
  - ai-vector-howto.md
---

# Publishing a Koan app with NativeAOT

A Koan app is intended to publish as a self-contained **NativeAOT deployment**—no installed .NET runtime—when
every capability it uses is AOT-compatible. The deployment is a directory: the native executable may
travel with application assets and connector-native libraries. The framework wiring for AOT is decided in
[ARCH-0093](../decisions/ARCH-0093-nativeaot-substrate.md); this guide is the operational recipe.

> **Current boundary:** NativeAOT support is measured per RID and connector rather than assumed. `.github/workflows/aot-verify.yml` republishes and re-runs the proof nightly, so
> the claim below decays loudly rather than quietly.
> Verified 2026-08-21 on the pinned .NET 10.0.302 SDK with 10.0.10 runtime packs, on **win-x64 only**:
> [GardenCoop Chapter 1](../../samples/journeys/GardenCoop/01-GardenJournal/) (SQLite + Web) publishes to a native
> win-x64 executable and serves its reminders endpoint with `/health/ready` green, and
> [AotRelational](../../tests/Fixtures/AotRelational/) writes and reads through `Entity` against **SQLite,
> PostgreSQL, CockroachDB, MySQL and SQL Server** containers.

## Diagnostic commands

```bash
# Linux (x64/arm64) — clang is the linker, found on PATH:
dotnet publish path/to/App.csproj -c Release -r linux-x64 -p:KoanAot=true
```

The Linux form is the toolchain shape, not a verified result: nothing in this repository has published or run a
Linux or arm64 native build, and the cross-compilation toolchain differs enough that the win-x64 proof does not
carry over by inference. Treat a Linux publish as work you are measuring, not work someone measured for you.

```cmd
:: Windows (x64) — publish inside the VC dev environment:
call "...\VC\Auxiliary\Build\vcvars64.bat"
dotnet publish path\to\App.csproj -c Release -r win-x64 -p:KoanAot=true -p:IlcUseEnvironmentalTools=true
```

## 1. Opt in (`-p:KoanAot=true`)

The app project gates `PublishAot` behind a `KoanAot` flag so AOT never perturbs the normal
solution build or CI, and never flows `PublishAot` to the netstandard2.0 source generators (a
global `PublishAot` trips `NETSDK1207`). Add to the app `.csproj`:

```xml
<PropertyGroup Condition="'$(KoanAot)' == 'true'">
  <PublishAot>true</PublishAot>
</PropertyGroup>
```

Then publish with `-p:KoanAot=true`. (In-repo dogfood projects also `<Import>` the Koan build
targets explicitly; PackageReference consumers get them automatically.)

## 2. What the framework does for you

Referencing `Sylin.Koan.Core` makes the build emit **`obj/koan.trimroots.xml`** for any trimming/AOT
publish — an ILLink descriptor that roots every Koan module (`preserve="all"`) from the same
`@(ReferencePath)` filter that drives the composition lockfile and the single-file manifest. This is
mandatory under AOT: ILC starts reachability at your entry point, so a Reference=Intent connector
(referenced but never symbol-used) would otherwise be trimmed and its source-generated
`[ModuleInitializer]` would never run — boot would discover no adapters. Whole-assembly preservation
is deliberate because Koan discovery is reflection-deep (registrars are built via
`Activator.CreateInstance`).

You do **not** hand-maintain a trim-roots file for the framework, and Koan's source generator emits compile-time `EntityShapeRegistry` metadata (`GeneratedEntityShapeSpec<TEntity>`) for every concrete `Entity` automatically ([ARCH-0149](../decisions/ARCH-0149-compile-time-entity-shape-registry-and-koan010-koan013.md)). You only root your **own** reflection-reached types (such as custom DTOs without a `JsonSerializerContext` or custom controllers) via a small `NativeAotRoots.xml` `TrimmerRootDescriptor`:

```xml
<ItemGroup>
  <TrimmerRootDescriptor Include="NativeAotRoots.xml" />
</ItemGroup>
```

```xml
<!-- NativeAotRoots.xml -->
<linker>
  <assembly fullname="MyApp">
    <type fullname="MyApp.MyEntity" preserve="all" />
    <type fullname="MyApp.MyController" preserve="all" />
  </assembly>
</linker>
```

For a single reflection-reached type you can root it inline instead, with
`[DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(MyEntity))]` on a method that runs at
startup — equivalent to a descriptor entry, kept next to the code that needs it.

Referencing `Sylin.Koan.Core` also pins **MVC's model-metadata feature switch** for the publish.
NativeAOT folds ASP.NET Core feature switches into constants at link time, and the SDK default turns
enhanced model metadata off — in that mode ASP.NET Core's own simple-type binder throws on every
parameterized controller action, which under Koan means every `EntityController<T>` route. MVC
controllers are not an officially supported NativeAOT surface ("minimal APIs are"; controller support
survived as a happy accident), so `Sylin.Koan.Core.targets` holds
`MvcEnhancedModelMetadataSupport=true` for every consuming application: with your entity/controller
trim roots declared above, the published binary serves the full Entity journey. If your
`Sylin.Koan.Core` package predates this pin, opt in yourself:

```xml
<PropertyGroup>
  <MvcEnhancedModelMetadataSupport>true</MvcEnhancedModelMetadataSupport>
</PropertyGroup>
```

Applications that prefer the SDK default can restore it with `<KoanEnhancedModelMetadata>false</KoanEnhancedModelMetadata>`.

## 3. Prerequisites

**Linux** (the AOT linker is `clang`):

```bash
sudo apt-get install -y clang zlib1g-dev binutils libicu-dev   # Debian/Ubuntu
```

- `clang` + `zlib1g-dev` — the ILC linker toolchain.
- `binutils` — provides `objcopy` (ILC strips/links symbols with it).
- `libicu-dev` — the .NET **SDK/CLI** needs ICU; without it `dotnet` fails fast on a minimal box.
  (The published app uses `InvariantGlobalization` and does not need ICU at runtime.)

**Windows** (the AOT linker is MSVC `link.exe`):

- Visual Studio (or Build Tools) with the **Desktop development with C++** workload.
- Publish from a **Developer command prompt** (`vcvars64.bat`) and pass
  `-p:IlcUseEnvironmentalTools=true`. ILC's stock toolchain probe (`findvcvarsall.bat`) captures the
  nested `vcvarsall` stderr ("`'vswhere.exe' is not recognized`") into the linker-path variable and
  corrupts it when `vswhere` is off `PATH`; `IlcUseEnvironmentalTools` skips the probe and uses the
  ambient `PATH`/`LIB`/`INCLUDE` that `vcvars64` already set.

## 4. Constraints baked into the floor (so AOT just works)

- **Serialization is `System.Text.Json` (`KoanJson`).** Koan's canonical wire, admission, and document serializer is `System.Text.Json` configured via `Koan.Core.Json.KoanJson` (`KoanJson.WireOptions`, `KoanJson.CreateWireOptions()`, `KoanJson.CreateAdmissionOptions()`). Under NativeAOT, pair `KoanJson` with a source-generated `JsonSerializerContext` (or trim roots on your DTOs/entities, step 2) so `System.Text.Json` never needs late-bound reflection.
- **The relational tier is Dapper-free — all of it.** Dapper emitted IL at runtime
  (`PlatformNotSupportedException` under AOT), which once split the adapters into an AOT floor and a
  server tier. It is gone: every relational adapter (SQLite, PostgreSQL/CockroachDB, SQL Server, MySQL)
  reads and writes through the hand-rolled `Koan.Data.Relational.Ado` helpers, so nothing on this path
  emits IL and every relational backend is publishable. See DATA-0120 and ARCH-0093.
- **SQL Server needs globalization data.** `Microsoft.Data.SqlClient` refuses to open a connection in
  globalization-invariant mode — `NotSupportedException: Globalization Invariant Mode is not supported`,
  from `SqlConnection.TryOpen`. Publish a SQL Server application with `InvariantGlobalization=false`.
  This is the driver's own refusal, not an AOT limit: it applies to a JIT build in invariant mode too,
  and it is the one provider-specific constraint measured across the five relational backends.
- **No `dynamic`.** The DLR can't bind under AOT. Koan's hot paths avoid it.
- **Native dependencies are unverified for the candidate.** GardenCoop retains `e_sqlite3` packaging intent, but the
  current compiler failure occurs before the application can prove that deployment. Treat every native connector and
  RID as a separate publish-and-run claim.
- **Globalization.** Set `<InvariantGlobalization>true</InvariantGlobalization>` in the app project
  (the floor doesn't need culture data) — **unless the app uses SQL Server**, which refuses that mode
  outright (see above). Otherwise the AOT binary needs ICU present on the target.
  Note the **build/SDK** box still needs `libicu` regardless — `dotnet` itself fails fast without it.

## 4b. Ship the app's content beside the binary

A single binary is still a folder: anything the app reads at runtime must be published next to it. The
SDK auto-includes `appsettings.json` only for the **Web** SDK; a plain `OutputType=Exe` app (and any
side-loaded asset, e.g. an embedding model) needs explicit `CopyToPublishDirectory`:

```xml
<ItemGroup>
  <Content Include="appsettings.json" CopyToPublishDirectory="PreserveNewest" />
  <Content Include="..\..\assets\models\all-MiniLM-L6-v2\model_quantized.onnx"
           Link="models\model_quantized.onnx" CopyToPublishDirectory="PreserveNewest" />
</ItemGroup>
```

Resolve such paths against `AppContext.BaseDirectory` (the exe's directory), never
`Assembly.Location` (empty in a single-file/AOT app).

## 5. Known gaps (avoid or work around)

- **`linux-arm64`** is the appliance/edge RID. Building on an arm64 host is straightforward (same
  steps, `-r linux-arm64`); cross-compiling from x64 needs the aarch64 cross toolchain or a
  `buildx`/arm64 builder.

- **Compiled Entity and AI shapes (`EntityShapeRegistry`).** Koan's `RegistrySourceGenerator` emits compile-time `GeneratedEntityShapeSpec<TEntity>` descriptors via `EntityShapeRegistry.Register<TEntity, TKey>(...)` at `[ModuleInitializer]` ([ARCH-0149](../decisions/ARCH-0149-compile-time-entity-shape-registry-and-koan010-koan013.md)), supplying static delegates for `Id` accessors, property lookups, storage bindings, and traits (`IEntityTraitAttribute`) without `MakeGenericType`, `Activator.CreateInstance`, or `Expression.Compile()`. It also registers `AiAgent`/`AiJudge`/`AiPlaybook` descriptors into `AiWorkRegistry` so NativeAOT runs Entity operations, prompts, and `[Tools<T>]` bindings without late-bound attribute scanning.
- **Compile-time diagnostics (`KOAN001`–`KOAN015`).** Roslyn analyzers (`EntityAnnotationAnalyzer`) validate Entity, classification, TTL, concurrency, and AI declarations before publish, catching trimming and composition hazards early:
  - `KOAN001`: `[Index]` and `[Searchable]` cannot be applied to `[Classified]`, `[IgnoreStorage]`, or `[NotMapped]` properties.
  - `KOAN002`: `[Classified]` requires a readable and writable non-`init` `string` property.
  - `KOAN003`: `[Parent]` target type must implement `Koan.Data.Abstractions.IEntity`.
  - `KOAN004`: `[Timestamp]` and `[Parent]` cannot be combined with `[IgnoreStorage]`, `[NotMapped]`, or `[Classified]`.
  - `KOAN005`: `[Understand<T>]` requires an accessible writable non-`init` property assignable from `T`.
  - `KOAN006`: `[Classified]` properties cannot be referenced in `[Prompt]` templates or prompt interpolations without `[AllowClassifiedAi]`.
  - `KOAN007`: `[Understand<T>]` cannot target `object`/`dynamic` or declare public readable `object`/`dynamic` properties.
  - `KOAN008`: `[Tools<T>]` target entities implementing `IEntity` must carry `[Mcp]` or `[McpEntity]`.
  - `KOAN009`: `[Prompt]` and `[Embed]`/`[Embedding]` templates must reference valid public readable properties on their target type.
  - `KOAN010`: `[Version]`/`[ConcurrencyToken]`/`[ConcurrencyCheck]` allows at most one property of type `long`, `int`, or `string` with both getter and setter.
  - `KOAN011`: Entities cannot declare `__koan_type` or public properties differing only by case.
  - `KOAN012`: `[Embedding]`/`[Embed]` `Template` and `Properties` cannot reference `[Privileged]`/`[Classified]` without `[AllowClassifiedAi]`, or `[Secret]` unconditionally.
  - `KOAN013`: Properties cannot combine `[Privileged]` directly with `[Classified]`, or `[Classified]` with `[IgnoreStorage]`/`[NotMapped]`.
  - `KOAN014`: `[Ttl]` requires a property of type `DateTimeOffset`, `DateTimeOffset?`, `DateTime`, or `DateTime?`.
  - `KOAN015`: `[Parent]` with `OnDelete = DeleteBehavior.SetNull` requires a nullable foreign key property.

(All four `[Embed]` text strategies — `Template`, `Properties`/`AllStrings`, and `FullJson` —
are AOT-clean: text is built over compiled shape metadata + string ops, and `FullJson` uses `System.Text.Json` via `KoanJson`.)

## 6. Reproduce and verify

The scripted form of everything in this section is:

```powershell
pwsh scripts/aot-verify.ps1                   # the container-free cells
pwsh scripts/aot-verify.ps1 -Connectors All   # every backend, needs Docker
```

It publishes and runs, asserts the elected adapter by name so a fallback cannot pass, and runs daily in
`.github/workflows/aot-verify.yml`. Prefer it over publishing by hand; the manual steps below are what it
automates, and are here for when you need to look inside a failure.

Two constructs are rejected earlier than that, in the pull request that writes them: `scripts/aot-lint.ps1`
is leg F of the green ratchet and fails on `MetadataToken` or `(dynamic)` anywhere in `src/`. Both compile
and pass every suite on the JIT, and both have broken a published binary here before (§7). The lint is a
complement to the publish-and-run, not a substitute — a grep cannot enumerate what ILC forbids.

The boot report's `Registry`/`Inventory` blocks must list every discovered module — if the trim roots worked
you'll see all of them. Then exercise a real business path end-to-end.

**A web app on the embedded floor** (SQLite + Web), from a `vcvars64` prompt:

```powershell
dotnet publish samples/journeys/GardenCoop/01-GardenJournal/GardenCoop.C01.csproj `
  -c Release -r win-x64 -p:KoanAot=true -p:IlcUseEnvironmentalTools=true -o artifacts/aot/GardenCoopC01

./artifacts/aot/GardenCoopC01/GardenCoop.C01.exe --urls http://127.0.0.1:5000
# In another terminal:
Invoke-RestMethod http://127.0.0.1:5000/api/garden/reminders   # returns the derived reminders
Invoke-RestMethod http://127.0.0.1:5000/health/ready           # 200
```

**A server database.** [AotRelational](../../tests/Fixtures/AotRelational/) is one console app whose
source does not change across backends; `-p:Connector=` selects the driver, and it prints the adapter that
took the call before it writes, so a fallback cannot pass as a proof:

```powershell
dotnet publish tests/Fixtures/AotRelational/AotRelational.csproj `
  -c Release -r win-x64 -p:KoanAot=true -p:Connector=Postgres `
  -p:IlcUseEnvironmentalTools=true -o artifacts/aot/Postgres

$env:Koan__Data__Postgres__ConnectionString = "Host=localhost;Port=5432;Username=koan;Password=...;Database=koanaot"
./artifacts/aot/Postgres/AotRelational.exe    # adapter=NpgsqlRepository`2 … OK
```

`Connector` accepts `Sqlite`, `Postgres`, `Cockroach`, `MySql` and `SqlServer`; the sample's README carries the
connection-string variable for each. Verify the row landed in the store itself rather than trusting the read-back.

## 7. Troubleshooting

| Symptom | Cause / fix |
|---|---|
| `NotSupportedException: Globalization Invariant Mode is not supported` | `Microsoft.Data.SqlClient` refuses invariant mode. Publish the app with `-p:InvariantGlobalization=false` (§4). |
| `DirectoryNotFoundException` on `koan.references.manifest` | Fixed 2026-08-21. The manifest writer did not create the RID-specific intermediate directory, so only the **first** `-r <rid>` publish of a project failed. Update `Sylin.Koan.Core.targets`, or publish twice. |
| `MappingCompilationException: There is no metadata token available for the given member` | Fixed 2026-08-21. `MemberInfo.MetadataToken` does not exist under ILC; declaration order now goes through `Koan.Core.Reflection.DeclarationOrder`. |
| `CultureNotFoundException` during boot, naming a two-letter culture | Fixed 2026-08-21. `Assembly.GetName()` materializes the culture, which an invariant process cannot construct for a satellite resource assembly. Discovery now skips satellites. |
| `NETSDK1207` on a `Koan.*.Generators` project | A **global** `-p:PublishAot=true`. Use the `-p:KoanAot=true` gate (§1) so `PublishAot` is set only on the app. |
| Windows link error mentioning `vswhere` / `link.exe` | Publish inside `vcvars64` with `-p:IlcUseEnvironmentalTools=true` (§3), or install the **Desktop development with C++** workload (MSVC `link.exe`). |
| Boot throws missing-controller/entity `InvalidOperationException` | A reflection-reached type was trimmed — add it to `NativeAotRoots.xml` or `[DynamicDependency]` (§2). Koan modules are auto-rooted; this is for **your** types. |
| Every Entity request 500s in the published binary with `IsConvertibleType is not initialized ... IsEnhancedModelMetadataSupported ... false` | The MVC model-metadata pin is missing - your `Sylin.Koan.Core` predates it. Set `<MvcEnhancedModelMetadataSupport>true</MvcEnhancedModelMetadataSupport>` and republish (2). |
| `DllNotFoundException: e_sqlite3` | The native library was not published beside the executable. AOT is self-contained by default—do not force `--no-self-contained`; the connector's native bits travel with it. |
| `Reflection-based serialization has been disabled` | A type was serialized via `System.Text.Json` without a source-generated `JsonSerializerContext` or trim roots (§2, §4). Register a `JsonSerializerContext` or root the type in `NativeAotRoots.xml`. |
| Need a stack trace from the native binary | Publish with `-p:StripSymbols=false` (or `-p:IlcGenerateCompleteDebugInfo=true`) to keep symbols. |

Expect `IL2026`/`IL3050` trim/AOT warnings from ASP.NET Core MVC and dynamic/fallback reflection paths. Those warnings remain separate from the current fatal ILC analyzer exception.


