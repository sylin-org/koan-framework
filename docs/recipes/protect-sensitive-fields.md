---
type: RECIPE
recipe: protect-sensitive-fields
title: "Protect sensitive fields, secrets, and PII across every surface"
domain: security
status: current
last_updated: 2026-11-28
audience: [ai-agents, developers]
framework_version: v2.0.0
validation:
  status: source-verified
  scope: docs/recipes/protect-sensitive-fields.md - aligned with SEC-0041 ([Privileged], [Classified], [Secret], WirePolicy, [AllowClassifiedAi], KOAN012/KOAN013)
gets_you: "One property declaration that controls at-rest encryption, REST wire visibility, queryability, and automatic stripping from AI, MCP, SSE, and Vector metadata."
works_if: "Your Entities hold API keys, webhook secrets, PII/PHI/PCI fields, or internal business metrics that must not leak to callers or models."
costs: "Nothing extra to operate in Development. Production needs a key provider for encrypted [Classified] / [Secret] fields."
ingredients:
  - "one | [Privileged], [Secret], [Pii], [Phi], [Pci], and WirePolicy declarations | Sylin.Koan.Data.Core"
  - "one | AES-256-GCM at-rest encryption for [Classified] and [Secret] fields | Sylin.Koan.Classification"
  - "optional | REST WirePolicy enforcement and [Access] gating | Sylin.Koan.Web"
  - "optional | automatic stripping from MCP tool outputs and schemas | Sylin.Koan.Mcp"
---

# Protect sensitive fields, secrets, and PII across every surface

Declare field sensitivity once on the Entity property, and every Koan surface — REST, SSE, MCP, AI
prompts, embeddings, Vector metadata, and Canon logs — obeys that single declaration.

## When this is the answer

"Store a webhook signing secret that can be updated via POST/PATCH, encrypted at rest, and never sent
back over HTTP." "Encrypt customer email as PII, return it to authorized REST readers, and keep it out
of AI prompts and MCP tools." "Keep internal cost margin queryable and sortable in SQL without exposing
it to SSE, MCP, or AI."

Before 2.0, every `[Classified]` field forced encryption at rest (blocking SQL indexes, `Where`,
`Sort`, and `Analytics`) while REST responses required manual `[JsonIgnore]` workarounds that broke
document persistence. Koan separates **storage encryption** from **wire and surface visibility**:

| Attribute | At rest | SQL `Where` / `Sort` / `Analytics` | REST output (`WirePolicy`) | MCP / SSE / Vector / Canon | AI prompts & `[Embed]` |
|---|---|---|---|---|---|
| `[Privileged]` | Plaintext | Yes | `Authorized` (or set `Wire`) | Stripped | Excluded (unless `[AllowClassifiedAi]`) |
| `[Pii]` / `[Phi]` / `[Pci]` / `[Classified("...")]` | Encrypted | No | `Authorized` (or set `Wire`) | Stripped | Excluded (unless `[AllowClassifiedAi]`) |
| `[Secret]` | Encrypted | No | `WriteOnly` (never echoed) | Stripped | **Never** (even with `[AllowClassifiedAi]`) |

## Assembly

```powershell
dotnet add package Sylin.Koan.Classification
```

Declare the sensitivity posture directly on the Entity:

```csharp
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

public class WebhookEndpoint : Entity
{
    public string Url { get; set; } = "";

    [Secret]
    public string SigningSecret { get; set; } = ""; // Encrypted at rest; write-only on REST; never in AI/MCP/SSE

    [Pii]
    public string? OwnerEmail { get; set; }         // Encrypted at rest; readable by authorized REST callers; stripped from AI/MCP/SSE

    [Privileged]
    public decimal InternalCostScore { get; set; }  // Plaintext & SQL-indexable/aggregatable; stripped from AI/MCP/SSE/Vector/Canon

    [Privileged(Wire = WirePolicy.Redact)]
    public string? InternalAuditNote { get; set; }  // Accepted on write; redacted on REST output & filter/sort queries

    [IgnoreStorage]
    public string? EphemeralUiState { get; set; }   // Excluded from JSON/document persistence & OpenAPI without [JsonIgnore]
}
```

### How `WirePolicy`, `EntityScope<T>.Select(...)`, and OpenAPI interact

- **`WirePolicy.Authorized`** (default on `[Privileged]`, `[Pii]`, `[Phi]`, `[Pci]`): returned to REST
  callers admitted by endpoint and property `[Access]` rules (`FieldAccess`), while still stripped
  from MCP, SSE, Vector metadata, Canon footprints, and AI prompts/embeddings.
- **`WirePolicy.WriteOnly`** (default on `[Secret]`): accepted on `POST`/`PUT`/`PATCH` when the
  caller has write access and persisted encrypted, **never** serialized in REST responses, **never**
  filterable/sortable or readable via REST query paths or JSON Patch `copy`/`move`/`test`, refused by
  `EntityScope<T>.Select(...)` projections (`await WebhookEndpoint.Select(x => x.SigningSecret)`
  throws rather than leaking; `EntityScope<T>.Select(...)` also enforces `FieldAccess` read rules),
  marked `writeOnly: true` in `Sylin.Koan.Web.OpenApi` (`EntitySchemaTransformer`), and
  **unconditionally** blocked from AI even if `[AllowClassifiedAi]` is present.
- **`WirePolicy.Redact`**: accepted on write, excluded from REST output, REST filter/sort queries,
  and `EntitySchemaTransformer` OpenAPI schemas.
- **`[IgnoreStorage]` / `[NotMapped]`**: excludes transient properties from JSON/document
  persistence and OpenAPI schemas without `[JsonIgnore]` workarounds.

### Opting specific non-secret fields into AI (`[AllowClassifiedAi]`)

By default, `[Privileged]` and `[Classified]` properties are excluded at both compile time and runtime
from `[Prompt]` templates, `Ai.Understand<T>`, and `[Embed]` / `[Embedding]`:

- Compile-time analyzer **`KOAN012`** warns when `[Embed]` / `[Embedding]` references a
  `[Privileged]` or `[Classified]` property without `[AllowClassifiedAi]` (or references `[Secret]`
  / `WirePolicy.WriteOnly` unconditionally).
- Compile-time analyzer **`KOAN013`** warns when `[Privileged]` is combined directly with
  `[Classified]` on the same property, or `[Classified]` is combined with `[IgnoreStorage]` /
  `[NotMapped]`.

```csharp
using Koan.AI;

[Embed("{Title}. {SupportSummary}")]
public class CaseRecord : Entity
{
    public string Title { get; set; } = "";

    [Pii]
    [AllowClassifiedAi]
    public string SupportSummary { get; set; } = ""; // Permitted in AI/embeddings; still encrypted at rest and stripped from MCP/SSE
}
```

Depth: [SEC-0041 decision record](../decisions/SEC-0041-privileged-field-policy-hierarchy-and-wire-redaction.md) ·
[authorization how-to](../guides/authorization-howto.md).

## Prove it

1. **Behavior** — `POST` a record with `[Secret]` and `[Pii]` fields; `GET` it back over REST and
   assert `SigningSecret` is absent while `OwnerEmail` is present for an authorized caller; assert
   `InternalCostScore` (`[Privileged]`) supports `Where`/`Sort`/`Analytics` queries.
2. **Composition** — inspect the backing store directly to verify `[Secret]` and `[Pii]` are stored
   encrypted (`Sylin.Koan.Classification` active); inspect MCP tool output, SSE change events, and
   Vector metadata to verify all `[Privileged]` and `[Classified]` fields are stripped.
3. **Correction** — attempt to filter (`?filter=`), sort (`?sort=`), or JSON Patch `copy` on a
   `[Secret]` (`WirePolicy.WriteOnly`) or `WirePolicy.Redact` property over REST and assert the
   request is refused; assert `[AllowClassifiedAi]` on a `[Secret]` property still scrubs it from AI
   and triggers `KOAN012`.

## Boundaries

- Encryption at rest (`[Classified]`, `[Pii]`, `[Phi]`, `[Pci]`, `[Secret]`) requires
  `Sylin.Koan.Classification` and a production key provider outside Development.
- `[Privileged]` without `[Classified]` stays plaintext in storage so indexes, filters, sorts, and
  analytics keep working; do not use bare `[Privileged]` when regulatory encryption at rest is required.
- Field sensitivity complements — never replaces — `[Access]` and `EntityAccess<T>` row rules.

## Interacts with

**Authorization.** Property `[Access]` and `EntityAccess<T>` govern who may read or write a record at
all — see [control who can do what](control-who-can-do-what.md).

**Agent surfaces and AI.** Stripping `[Privileged]`/`[Classified]` keeps sensitive columns off
`{entity}_*` MCP tools and embeddings by default — see [let an agent use my app](let-an-agent-use-my-app.md)
and [search by meaning](search-by-meaning.md).
