---
type: REFERENCE
domain: operations
title: "NativeAOT deployment boundary"
audience: [developers, operators, architects, ai-agents]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-27
  status: verified
  scope: win-x64 NativeAOT substrate (compiled module manifests, trim roots, aot-lint, and AotRelational across SQLite/Postgres/Cockroach/MySQL/Firebird/CouchDB/SQL Server)
---

# NativeAOT deployment boundary

A Koan application can publish as a **NativeAOT deployment** — a native executable with no installed
.NET runtime — when every capability it uses is AOT-compatible. The deployment is a directory: the
executable travels with application assets and any connector-native libraries.

This sits outside the 2.x compatibility guarantee, and it is measured rather than assumed.

## What is ready

- **Compiled host composition & entity shapes:** `Koan.Core` emits compiled module manifests
  (`koan.modules.manifest`) and trim roots (`koan.trimroots.xml`) through its MSBuild targets, while
  `RegistrySourceGenerator` emits `EntityShapeRegistry` (`GeneratedEntityShapeSpec<T>`) registrations
  so `EntityShape<T>` resolves key/id accessors, adapters, storage bindings, traits, and property getters
  without runtime reflection under ILC trimming.
- **Compile-time Roslyn diagnostics:** `KOAN001`–`KOAN015` (plus module/contribution errors
  `KOAN0002`–`KOAN0005`) catch invalid entity shapes and sensitivity leaks at build time — including
  `KOAN010` (invalid/duplicate `[Version]` / concurrency token), `KOAN011` (`__koan_type` or
  case-colliding property names), `KOAN012` (sensitive property in `[Embedding]`/`[Embed]` without
  `[AllowClassifiedAi]`, or `[Secret]` unconditionally), `KOAN013` (conflicting `[Privileged]` /
  `[Classified]` / `[IgnoreStorage]` attributes), `KOAN014` (`[Ttl]` requires `DateTimeOffset`/`DateTime`),
  and `KOAN015` (`[Parent(..., OnDelete = DeleteBehavior.SetNull)]` requires a nullable property).
- **Static AOT guardrails:** `scripts/aot-lint.ps1` enforces zero `MemberInfo.MetadataToken` and zero
  `(dynamic)` dispatch across `src/`.
- **Relational backends:** [AotRelational](../../../tests/Fixtures/AotRelational/) writes and reads one
  entity through the ordinary `Entity` surface and publishes to a native **win-x64** executable across
  **SQLite, PostgreSQL, CockroachDB, MySQL, Firebird, CouchDB, and SQL Server** (`scripts/aot-verify.ps1`).
  The application code is identical; the connector reference and connection string decide which store answers.
- **Declarative AI & vector readiness:** `AiWorkRegistry` registers compiled `AiAgent` / `AiJudge`
  metadata without runtime reflection dependencies, and `Sylin.Koan.Data.Vector.Connector.InMemory` /
  `SqliteVec` + `Sylin.Koan.AI.Connector.Onnx` support AOT-published offline bundles (carrying model and
  native sidecars alongside the binary).

`.github/workflows/aot-verify.yml` republishes and re-runs the container-free cells nightly, so
framework-level AOT regressions fail loudly rather than quietly.

## What it costs

`Microsoft.Data.SqlClient` refuses globalization-invariant mode, so a build that references the SQL
Server connector carries ICU culture data and is correspondingly larger. The other relational
connectors publish invariant.

A connector's ordinary support status says nothing about whether it is trim- or AOT-safe. Those are
separate properties; always verify the exact capability set you compose with `dotnet publish`.

## What is not measured

Only **win-x64** is continuously exercised by the nightly workflow. Linux x64 and linux-arm64 require
their own published-and-run proof on the target RID; the cross-compilation toolchain differs enough
that win-x64 results do not carry over by inference.

## Publishing

[Publishing a Koan app with NativeAOT](../../guides/nativeaot-howto.md) is the operational recipe:
the pinned toolchain, the per-platform linker, and the diagnostic commands for reading an ILC
failure. The framework wiring behind it is decided in
[ARCH-0093](../../decisions/ARCH-0093-nativeaot-substrate.md).

For a smaller artifact without the native step, self-contained single-file publication remains
available:

```powershell
dotnet publish App.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
```

Application composition and Reference = Intent behave identically under every publication mode.
