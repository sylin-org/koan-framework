---
type: REFERENCE
domain: framework
title: "Generated API documentation"
audience: [developers, maintainers]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
---

# Koan Framework API documentation

The Koan API reference is generated automatically from the source code. Run the docs build script to refresh metadata and regenerate this site:

```powershell
pwsh scripts/build-docs.ps1 -ConfigPath docs/api/docfx.json
```

## Contents

- API surface grouped by namespace
- Inheritance and implementation diagrams
- Parameter and return type summaries

For runtime HTTP contracts (OpenAPI 3.1 schemas over `EntityController<T>`, `KeysetPage<T>`, `Lifecycle.States` transitions, `[Command]` endpoints, and `[Secret]`/`[Timestamp]` wire policies via `Sylin.Koan.Web.OpenApi`), see [OpenAPI 3.1 and typed clients](../guides/openapi-and-clients.md) and [WEB-0093](../decisions/WEB-0093-truthful-openapi-3-1-entity-and-command-schemas.md).
