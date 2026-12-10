---
type: REFERENCE
domain: identity
title: "Field classification and cross-surface access"
audience: [developers, operators, architects, ai-agents]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: verified
  scope: PrivilegedAttribute, WirePolicy, ClassifiedAttribute hierarchy, AllowClassifiedAi, KOAN006/KOAN012/KOAN013, and cross-surface EntityAccess<T> parity
---

# Field classification and cross-surface access

Koan models field sensitivity and row access once on the `Entity` and enforces both uniformly across
REST, MCP, Analytics, Vector/Search, AI, SSE, and Canon. Application models state *what a field means*
and *who may read or write a record*; the framework enforces encryption, wire shaping, prompt guards,
and pre-query row constraints everywhere that model travels.

## Field sensitivity hierarchy (`[Privileged]` → `[Classified]`)

Sensitivity starts at `[Privileged]` and adds storage encryption at `[Classified]`
([SEC-0041](../../decisions/SEC-0041-privileged-field-policy-hierarchy-and-wire-redaction.md)):

| Attribute | Encrypts at rest | SQL index / aggregate | Default `WirePolicy` | Ambient surfaces (MCP, SSE, AI, Vector, Canon) |
|---|---|---|---|---|
| `[Privileged]` | No (`FieldPolicy.EncryptAtRest = false`) | Yes (plaintext in store) | `WirePolicy.Authorized` | Stripped unless explicitly allowed (`[AllowClassifiedAi]` for AI) |
| `[Classified("...")]` | Yes (`FieldPolicy.EncryptAtRest = true` with `Sylin.Koan.Classification`) | No (AES-256-GCM envelope) | `WirePolicy.Authorized` | Stripped unless explicitly allowed |
| `[Pii]` / `[Phi]` / `[Pci]` | Yes | No | `WirePolicy.Authorized` | Stripped unless explicitly allowed |
| `[Secret]` | Yes | No | `WirePolicy.WriteOnly` | Always stripped; **never** allowed in AI or Vector |

```csharp
using Koan.AI;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

public class PatientNote : Entity
{
    [Privileged]                              // plaintext & indexable in SQL; stripped from MCP/SSE/AI/Vector/Canon
    public string ReferralCode { get; set; } = "";

    [Pii]                                     // encrypted at rest; serialized when [Access] permits
    public string Email { get; set; } = "";

    [Phi, AllowClassifiedAi]                  // encrypted at rest; explicitly opted into non-secret AI work
    public string ClinicalSummary { get; set; } = "";

    [Privileged(Wire = WirePolicy.Redact)]    // accepted on input; stripped on REST responses and caller filters
    public string InternalFlag { get; set; } = "";

    [Secret]                                  // [Classified("secret")] with WirePolicy.WriteOnly
    public string ApiToken { get; set; } = "";
}
```

### `WirePolicy` on HTTP, query, and OpenAPI surfaces

`FieldPolicy.Resolve(member)` computes each property's effective `WirePolicy`:

- **`WirePolicy.Authorized`** (default for `[Privileged]`, `[Classified]`, `[Pii]`, `[Phi]`, `[Pci]`):
  serialized on REST responses when caller `[Access]` permits read, and queryable by authorized callers.
- **`WirePolicy.WriteOnly`** (default for `[Secret]`): accepted on input when allowed, **never** emitted
  in REST responses, refused on caller `?filter=` / `?sort=` queries, excluded from OpenAPI read
  models (`writeOnly: true`, `format: "password"` in `EntitySchemaTransformer`), and **unconditionally
  forbidden** in AI prompts, `Understand<T>`, and embeddings even if `[AllowClassifiedAi]` is present.
- **`WirePolicy.Redact`**: accepted on input when allowed, stripped from REST responses and OpenAPI
  schemas, refused on caller `?filter=` / `?sort=` queries, and excluded from ambient surfaces.

### Inheritance: strictest wins

Every declaration on a property and on each property it overrides counts
([SEC-0047](../../decisions/SEC-0047-access-metadata-is-inherited-strictest-wins.md)). An override that leaves the
attribute off keeps what its base declared, and an override that restates one never loosens it: the member is privileged
when any declaration says so, encrypted at rest when any is `[Classified]` (or a sugar form), and takes the most
restrictive `WirePolicy` (`WriteOnly` over `Redact` over `Authorized`). `[NotMapped]`, `[IgnoreStorage]`,
`[EmbeddingIgnore]` and `[AllowClassifiedAi]` on the overridden property hold for the override too. A member that hides
(`new`) a base property of the same name keeps that property's sensitivity (privileged, classified, wire policy,
server-owned); whether it is stored, embedded or opted in to AI is its own declaration. The Entity
descriptor and every other reader (owned objects, DTOs, OpenAPI, MCP, AI) apply the same fold, `MemberFacts`.

```csharp
public abstract class Note : Entity
{
    [Privileged(Wire = WirePolicy.Redact)]
    public virtual string Internal { get; set; } = "";
}

public sealed class TeamNote : Note
{
    [Privileged]                              // still Redact: the base's declaration holds
    public override string Internal { get; set; } = "";
}
```

### AI opt-in and compile-time guards (`KOAN006`, `KOAN012`, `KOAN013`)

`[AllowClassifiedAi]` (on a property, entity, or AI work type) opts non-`WriteOnly` `[Privileged]`
and `[Classified]` fields into `[Prompt]` templates, `Understand<T>`, and `[Embed]`/`[Embedding]`. Both
compile-time Roslyn analyzers and runtime AI pipelines enforce the exact same boundary:

- **`KOAN006`** — warns when a `[Privileged]` or `[Classified]` property flows into a `[Prompt]`
  template or prompt string interpolation without `[AllowClassifiedAi]`.
- **`KOAN012`** — warns when `[Embedding]` / `[Embed]` `Template` or `Properties` references a
  `[Privileged]` or `[Classified]` property without `[AllowClassifiedAi]`, or references `[Secret]`
  (`WirePolicy.WriteOnly`) unconditionally.
- **`KOAN013`** — warns when a property declares conflicting attributes: combining `[Privileged]`
  directly with `[Classified]` (because `[Classified]` already inherits `[Privileged]`), or combining
  `[Classified]` with `[IgnoreStorage]` / `[NotMapped]`.

## Cross-surface `EntityAccess<T>` parity

`[Access(...)]` and `EntityAccess<T>` enforce the same caller gate, row-level read constraint, and
server-truth write rules across every Koan projection
([SEC-0042](../../decisions/SEC-0042-cross-surface-entity-access-parity-across-mcp-analytics-vector-and-sse.md)):

| Surface | What is enforced |
|---|---|
| **REST (`EntityController<T>`)** | Endpoint gate, `EntityAccess<T>` row constraints on reads/writes/deletes, `WirePolicy` redaction, and `[Writes]`-scoped field checks |
| **MCP entity, search & domain verbs** | Caller gate and `EntityAccess<T>` row constraints on CRUD, `{entity}_search`, `{entity}_{method}`, and `{entity}_{verb}` transitions; `[Privileged]` and `[Secret]` stripped |
| **Analytics (`AnalyticsController<T>` / catalog)** | Enforces `EntityAuthorization.Decide` and folds `EntityAccess<T>` + hook read filters into `AnalyticsAskOptions.Filter` (bypassing shared unscoped projections when a caller scope filter is active) |
| **Vector & text search (`Entity.Ai.Search`, `Entity.Search`)** | Pushes `EntityAccess<T>` read constraints into pre-TopK vector metadata, lexical FTS, and hybrid filters so unauthorized rows never compete for Top-K slots |
| **SSE change streams (`[StreamChanges]`)** | Filters both upserts and deletes against the subscriber's `EntityAccess<T>` read scope and strips `[Privileged]` / `[Classified]` fields |
| **`[Declared]` `[Writes]` + `[Access]`** | Evaluates member-level `[Access]` only for members the request body actually names, so partial updates on non-restricted fields succeed without tripping unrelated restricted members |

## Deeper contracts

- [Identity and isolation](index.md)
- [SEC-0041 — Privileged field policy hierarchy and wire redaction](../../decisions/SEC-0041-privileged-field-policy-hierarchy-and-wire-redaction.md)
- [SEC-0042 — Cross-surface EntityAccess parity](../../decisions/SEC-0042-cross-surface-entity-access-parity-across-mcp-analytics-vector-and-sse.md)
- [Classification package](../../../src/Koan.Classification/README.md)
