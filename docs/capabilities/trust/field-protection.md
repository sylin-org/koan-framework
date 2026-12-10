---
type: REFERENCE
domain: security
title: "Field sensitivity and at-rest protection"
audience: [ai-agents, developers]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: passed
  scope: docs/capabilities/trust/field-protection.md - [Privileged] root, WirePolicy (Authorized / WriteOnly / Redact), [Classified] / [Pii] / [Phi] / [Pci] / [Secret] at-rest encryption, and [AllowClassifiedAi] runtime+analyzer parity (SEC-0041)
---

# Field sensitivity and at-rest protection

Mark internal fields `[Privileged]` (plaintext and SQL-queryable), personal or regulated fields `[Pii]` / `[Phi]` / `[Pci]` (encrypted at rest, authorized REST only), or write-only credentials `[Secret]` (encrypted at rest, never echoed on any wire) — and let every Koan pillar enforce that single declaration (`SEC-0041`).

## You need

| Piece | Package | Note |
|---|---|---|
| `[Privileged]`, `WirePolicy`, `[Classified]`, `[Pii]`, `[Phi]`, `[Pci]`, `[Secret]` | `Koan.Data.Abstractions` (arrives with every Entity app) | wire redaction across REST, SSE, MCP, Vector, AI, and Canon works automatically |
| At-rest field encryption (`EncryptAtRest = true`) | `Sylin.Koan.Classification` | encrypts `[Classified]` (`[Pii]`, `[Phi]`, `[Pci]`, `[Secret]`) writable string properties via AES-256-GCM |
| Durable rows the declarations protect | a Koan Data connector, e.g. `Sylin.Koan.Data.Connector.Sqlite` | without one, Entity verbs fail: `Koan Data has no provider candidates. Reference a Data connector and call AddKoan().` |
| Local key custody | supplied automatically for Development | persists beside the application for restart continuity |
| Production key custody | application implementation | register the trusted key provider before `AddKoan()` |

## The constraint box

> **The constraint:** `[Privileged]` and `[Secret]` are **not** substitutes for production key
> custody or `[Access]` authorization. Local Development key custody is not production custody.
> Raw adapter or repository calls bypass Data transforms, existing plaintext is not backfilled
> automatically, and `[Classified]` encrypted strings cannot be indexed or filtered via `Where` /
> `Sort` / `Analytics` (use non-encrypted `[Privileged]` when an internal field needs SQL indexing
> or queries while staying invisible to MCP, SSE, Vector, Canon, and AI).

## Choose the declaration by meaning

| Declaration | `EncryptAtRest` | `WirePolicy` (REST) | MCP, SSE, Vector, Canon | AI prompts & embeddings |
|---|---|---|---|---|
| `[Privileged]` | `false` (plaintext, indexable, queryable) | `Authorized` | stripped / excluded | excluded unless `[AllowClassifiedAi]` (`KOAN006`, `KOAN012`) |
| `[Privileged(Wire = WirePolicy.Redact)]` | `false` (plaintext, indexable, queryable) | `Redact` (stripped on REST output & caller queries) | stripped / excluded | excluded unless `[AllowClassifiedAi]` |
| `[Pii]` / `[Phi]` / `[Pci]` / `[Classified("...")]` | `true` (AES-256-GCM envelope; writable `string` only) | `Authorized` | stripped / excluded | excluded unless `[AllowClassifiedAi]` |
| `[Secret]` | `true` (AES-256-GCM envelope; writable `string` only) | `WriteOnly` (accepted on write; **never** echoed on REST, filter, sort, or JSON Patch copy/move/test) | stripped / excluded | **forbidden unconditionally** (`KOAN012`, `FieldPolicy.IsNeverForAi`) |

`EncryptAtRest` is the resolved `FieldPolicy`'s, true when the member carries any `[Classified]` form. Declarations on a
property and on each property it overrides all count and the strictest wins, so an override never loosens what its base
declared, and a member that hides (`new`) a sensitive base member of the same name keeps its sensitivity ([SEC-0047](../../decisions/SEC-0047-access-metadata-is-inherited-strictest-wins.md)).

Compile-time analyzers `KOAN002`, `KOAN004`, `KOAN006`, `KOAN012`, and `KOAN013` catch non-string `[Classified]` properties, `[Timestamp]`/`[Parent]` combinations, unopted AI prompt/embedding leaks, and conflicting sensitivity/exclusion attributes before startup.

## Declare field policies on an Entity

```csharp
using Koan.AI;                            // [AllowClassifiedAi]
using Koan.Data.Abstractions.Annotations; // [Privileged], [Pii], [Secret], WirePolicy
using Koan.Data.Core.Model;               // Entity

public class WebhookSubscription : Entity
{
    public string CallbackUrl { get; set; } = "";

    [Secret]
    public string SigningSecret { get; set; } = ""; // encrypted at rest; never returned on REST, MCP, SSE, or AI

    [Pii]
    public string? OwnerEmail { get; set; }         // encrypted at rest; returned to authorized REST callers only

    [Privileged]
    public decimal InternalRiskScore { get; set; }  // plaintext & queryable via Where/Sort; hidden from MCP, SSE, Vector, AI

    [Privileged(Wire = WirePolicy.Redact)]
    public string? InternalNotes { get; set; }      // plaintext & queryable in code; stripped on REST output
}
```

## Leaves

- **Decision guide and receipt:** [harden for production](../../recipes/harden-for-production.md)
- **OpenAPI projection:** [OpenAPI 3.1 contracts](../web/openapi.md) (`[Secret]` projects `writeOnly: true`; `WirePolicy.Redact` is omitted)
- **Package contract:** working Entity declaration, custody setup, and boundaries:
  [Classification README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Classification/README.md)

Tenancy automatically scopes key derivation when both capabilities are active; it does not remove
the need for durable production custody.
