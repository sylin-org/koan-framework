---
id: SEC-0041
slug: privileged-field-policy-hierarchy-and-wire-redaction
domain: Security
status: Accepted
date: 2026-11-27
title: Root field sensitivity in [Privileged] with orthogonal encryption and WirePolicy enforcement across REST, SSE, MCP, AI, Vector, and Canon
related:
  - ARCH-0098
  - ARCH-0147
  - ARCH-0149
  - WEB-0083
---

# SEC-0041: Root field sensitivity in [Privileged] with orthogonal encryption and WirePolicy enforcement across REST, SSE, MCP, AI, Vector, and Canon

## Context

Previously, `ClassifiedAttribute` (`[Pii]`, `[Phi]`, `[Pci]`, `[Secret]`) served as the sole field-sensitivity marker in `Koan.Data.Abstractions`, conflating two orthogonal concerns:

1. **At-rest ciphertext vs. privileged plaintext:** Marking a field `[Classified]` forced AES-256-GCM randomized-nonce encryption on writable `string` properties only — forbidding `[Index]`, `Where`, `Sort`, and `Analytics`. Applications could not declare an internal non-encrypted field (`[Privileged] public decimal InternalMargin { get; set; }`) that stayed SQL-indexable and queryable while remaining excluded from MCP, SSE, AI prompts, embeddings, and logs without stacking multiple pillar-specific ignore attributes.
2. **Inconsistent wire and AI enforcement:** MCP (`McpFieldPolicy`) and SSE (`StreamChangesEndpointContributor`) stripped `[Classified]` fields, whereas `Koan.Web` REST (`FieldAccess`) ignored `[Classified]` completely — echoing `[Secret]` values in plaintext HTTP responses unless `[JsonIgnore]` was added (which broke JSON-document storage). Meanwhile, `Koan.Data.AI` (`EntityUnderstandingExtensions` and `EmbeddingMetadata`) ignored `[AllowClassifiedAi]` at runtime despite `KOAN006` permitting it at compile time.

**The business sentence:** mark a field `[Privileged]` when it is internal-only, `[Pii]`/`[Phi]`/`[Pci]` when it is encrypted personal/regulated data readable by authorized REST callers, or `[Secret]` when it is encrypted and write-only (never echoed on any wire), and let every Koan pillar enforce that single declaration consistently.

```csharp
public class WebhookEndpoint : Entity
{
    public string Url { get; set; } = "";

    [Secret]
    public string SigningSecret { get; set; } = ""; // Encrypted at rest; accepted on write; NEVER echoed on REST, SSE, MCP, AI, or logs

    [Pii]
    public string? OwnerEmail { get; set; }         // Encrypted at rest; returned to authorized REST readers; stripped from MCP, SSE, AI, Vector, & logs

    [Privileged]
    public decimal InternalCostScore { get; set; }  // Plaintext & SQL-indexable; stripped from MCP, SSE, AI, Vector, & logs
}
```

## Decision

1. **Introduce `PrivilegedAttribute`, `WirePolicy`, and `FieldPolicy` in `Koan.Data.Abstractions.Annotations`.**
   - `PrivilegedAttribute` targets any property (`EncryptAtRest => false`, `Wire = WirePolicy.Authorized`).
   - `ClassifiedAttribute(string category) : PrivilegedAttribute` sets `EncryptAtRest => true`.
   - `PiiAttribute`, `PhiAttribute`, and `PciAttribute` inherit `ClassifiedAttribute` with `Wire = WirePolicy.Authorized`.
   - `SecretAttribute` inherits `ClassifiedAttribute` with `Wire = WirePolicy.WriteOnly`.
   - `WirePolicy` defines three REST output postures: `Authorized` (returned to REST callers admitted by endpoint and property `[Access]`), `WriteOnly` (accepted on input, never serialized on REST output or readable via REST filter/sort/patch-copy), and `Redact` (excluded from REST output).
2. **Preserve indexing, filtering, sorting, and analytics on non-encrypted `[Privileged]` fields.** `ClassifiedPropertyBag`, `FieldPathResolver`, `MemberPathResolver`, `IndexMetadata`, `MappingIndexCompiler`, and `AnalyticsRecipe` gate only on `EncryptAtRest` (`ClassifiedAttribute`), keeping plaintext `[Privileged]` fields indexable, queryable, sortable, and aggregatable in storage while `EntityJsonSerialization` persists all stored fields (including `WriteOnly` `[Secret]`).
3. **Enforce `PrivilegedAttribute` and `WirePolicy` across all outbound and agentic boundaries:**
   - **REST (`Koan.Web.Authorization.FieldAccess`):** `WirePolicy.WriteOnly` (`[Secret]`) and `WirePolicy.Redact` deny `CanRead` unconditionally across `EntityController`, `FieldAccessResultFilter`, `DemandFilter`, `DemandReadPath`, and JSON Patch `copy`/`move`/`test`, while keeping `CanWrite` governed by `[Access]`. `WirePolicy.Authorized` follows endpoint and property `[Access]`.
   - **MCP (`McpFieldPolicy`), SSE (`StreamChangesEndpointContributor`), Vector (`ScopedVectorRepository`, `VectorMetadataMaterializer`, `VectorSchemaAutoGenerator`, `VectorFilterableMetadata`), and Canon (`ReconcileContributor`):** Exclude or redact all `PrivilegedAttribute` properties (both plaintext `[Privileged]` and encrypted `[Classified]`).
   - **AI & Embeddings (`EntityUnderstandingExtensions`, `EmbeddingMetadata`):** Exclude all `PrivilegedAttribute` properties by default; honor `[AllowClassifiedAi]` at runtime on the entity or property for non-`WriteOnly` fields while unconditionally excluding `[Secret]` (`WirePolicy.WriteOnly`) and honoring `[EmbeddingIgnore]` in `FullJson` embeddings.

## Consequences

- **Positive:** `[Secret]` values can be written via `POST`/`PUT`/`PATCH` and persisted encrypted without ever leaking back over REST, SSE, MCP, AI, Vector metadata, or Canon audit logs.
- **Positive:** Internal business fields (`[Privileged]`) keep full relational indexing and `Where`/`Sort`/`Analytics` support while staying invisible to MCP tools, SSE streams, and AI prompts.
- **Positive:** `[AllowClassifiedAi]` now works symmetrically at compile time (`KOAN006`/`KOAN012`) and runtime (`Koan.Data.AI`).

## Coalescence

- **Owners:** `Koan.Data.Abstractions` (`PrivilegedAttribute`, `ClassifiedAttribute`, `WirePolicy`, `FieldPolicy`), `Koan.Web` (`FieldAccess`), `Koan.Web.Sse` (`StreamChangesEndpointContributor`), `Koan.Mcp` (`McpFieldPolicy`), `Koan.Data.Vector` (`ScopedVectorRepository`, `VectorMetadataMaterializer`), `Koan.Data.Vector.Abstractions` (`VectorSchemaAutoGenerator`), `Koan.Data.AI` (`EntityUnderstandingExtensions`, `EmbeddingMetadata`, `VectorFilterableMetadata`), and `Koan.Canon` (`ReconcileContributor`).
