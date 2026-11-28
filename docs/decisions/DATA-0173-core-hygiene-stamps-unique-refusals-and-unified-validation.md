---
id: DATA-0173
slug: core-hygiene-stamps-unique-refusals-and-unified-validation
domain: Data
status: Accepted
date: 2026-11-27
title: Fold field hygiene into Data.Core write stamps, honor [IgnoreStorage] in JSON documents, add [Unique] 409 refusals, and unify multi-field validation
related:
  - DATA-0122
  - DATA-0150
  - DATA-0172
  - ARCH-0098
  - WEB-0086
---

# DATA-0173: Fold field hygiene into Data.Core write stamps, honor [IgnoreStorage] in JSON documents, add [Unique] 409 refusals, and unify multi-field validation

## Context

Pre-2.0 audits of `Koan.Data.Core`, `Koan.Data.Hygiene`, `Koan.Web`, and `Koan.Mcp` exposed four structural disconnects in the core Entity write and validation pipeline:

1. **String hygiene (`[Trim]`, `[Lowercase]`, `[Uppercase]`) silently no-oped on ordinary Entities.** Although the attributes lived in `Koan.Data.Abstractions`, only `CanonEntity` executed them out of the box. Ordinary `Entity` classes required referencing a separate `Sylin.Koan.Data.Hygiene` package, which implemented `IFieldTransform` on a write-clone — leaving caller instances un-normalized in memory after `Save()`, running *after* validation (so `[Trim, Required]` accepted `"   "`), and causing `EntityCachePlan` (`IFieldTransformInspector.HasTransformsFor`) to disable distributed L2 caching.
2. **`[IgnoreStorage]` and `[NotMapped]` leaked into JSON document stores.** `EntityJsonSerialization.ApplyEntityDocumentContract` did not inspect `[IgnoreStorage]` or `[NotMapped]`, causing computed or transient properties to be persisted into SQLite JSON, MongoDB, Redis, CouchDB, and Couchbase documents unless `[JsonIgnore]` was also stacked (which in turn conflated wire visibility with storage persistence).
3. **Unique constraint violations escaped as `500 Internal Server Error`.** Store adapters classified unique index violations into `UniqueValueConflictException`, but `EntityEndpointService`, `CommandExtensions`, `EndpointToolExecutor`, and `McpRpcHandler` did not translate `UniqueValueConflictException` into a `Refusal` — turning duplicate `[Index(Unique = true)]` writes into unhandled `500` errors across REST, `ICommand<T>`, and MCP.
4. **Validation enforced only four DataAnnotations and failed on the first field.** `EntityValidationPlan` checked only `[Required]`, `[MaxLength]`, `[StringLength]`, and `[Range]`, silently ignoring `[EmailAddress]`, `[Url]`, `[Phone]`, `[RegularExpression]`, `[MinLength]`, `[Compare]`, custom `ValidationAttribute` subclasses, and `IValidatableObject`, while aborting on the first field failure instead of populating multi-field `Problem.Errors`.

**The business sentence:** declare normalization (`[Trim]`, `[Lowercase]`), uniqueness (`[Unique]`), transient members (`[IgnoreStorage]`), and validation rules (`[EmailAddress]`, `Lifecycle.Rule(...)`) directly on an `Entity`, and get consistent in-place normalization, L2 cache eligibility, clean JSON document storage, `409 Conflict` unique refusals, and multi-field `400` validation errors across Data, Commands, Web, and MCP with no extra package references.

```csharp
public class Customer : Entity, IConfiguredEntity
{
    [Trim, Required]
    public string Name { get; set; } = "";

    [Trim, Lowercase, EmailAddress, Unique]
    public string Email { get; set; } = "";

    public decimal CreditLimit { get; set; }

    [IgnoreStorage]
    public string Initials => Name.Length > 0 ? Name[..1] : "?";

    public static void Configure() => Lifecycle
        .Rule(c => c.CreditLimit, c => c.CreditLimit >= 0, "Credit limit cannot be negative.");
}
```

## Decision

1. **Fold `[Trim]`, `[Lowercase]`, and `[Uppercase]` into `Koan.Data.Core` as an in-place `IWriteStamp` and retire `Sylin.Koan.Data.Hygiene`.** `StorageWritePlan` compiles `HygieneWriteStamp` (`Priority = 50`) for annotated writable `string` properties. Normalization mutates the entity in place *before* `EntityValidationPlan.Validate` and *before* `CloneForWrite` / `ClassificationFieldTransform` encryption, keeping caller instances synchronized with stored state and keeping `IFieldTransformInspector.HasTransformsFor` `false` so L2 caching and online cutover remain active. `Sylin.Koan.Data.Hygiene` is retired and deleted.
2. **Honor `[IgnoreStorage]` and `[NotMapped]` in `EntityJsonSerialization`.** `ApplyEntityDocumentContract` disables document serialization and deserialization (`ShouldSerialize = false`, `Get = null`, `Set = null`, `IsRequired = false`) for properties carrying `[IgnoreStorage]` or `[NotMapped]` across all JSON/document persistence and cache codecs without altering HTTP or MCP wire serializers.
3. **Introduce `[Unique]` and translate `UniqueValueConflictException` to `409 Conflict` at refusal boundaries.** `UniqueAttribute` (`Koan.Data.Abstractions.Annotations`) compiles into `IndexMetadata` and `MappingIndexCompiler` identically to `[Index(Unique = true)]`. Data-layer persistence operations continue throwing `UniqueValueConflictException` (`DATA-0150` redacted message), while `CommandExtensions`, `EntityEndpointService`, `EndpointToolExecutor`, and `McpRpcHandler` translate `UniqueValueConflictException` into `Reason.Conflict("unique-value", ...)` (`409 Conflict` `Problem`).
4. **Unify all `ValidationAttribute` subclasses, `IValidatableObject`, and host-scoped `Lifecycle.Rule(...)` into multi-field `Reason.Invalid`.** `EntityValidationPlan` evaluates all `ValidationAttribute` annotations via `ValidationContext`, `IValidatableObject.Validate`, `IValidatedEntity.Validate`, and host-scoped `EntityLifecycleBuilder<TEntity>.Rule(...)` predicates, aggregating multi-field errors onto `Reason.Errors` (`IReadOnlyDictionary<string, string[]>`) so REST (`Answers.Refused`) and MCP (`ResponseTranslator` / `ToolAnswers`) return identical structured validation payloads.

## Consequences

- **Positive:** `[Trim]`, `[Lowercase]`, and `[Uppercase]` work on every `Entity` out of the box without disabling L2 distributed cache or leaving stale whitespace on returned instances.
- **Positive:** `[IgnoreStorage]` / `[NotMapped]` no longer require stacking `[JsonIgnore]` to prevent JSON-column or MongoDB persistence.
- **Positive:** Unique violations surface deterministically as `409 Conflict` (`word: "unique-value"`) across HTTP, Commands, and MCP while preserving existing `UniqueValueConflictException` repository contracts.
- **Positive:** Standard .NET validation attributes and fluent `Lifecycle.Rule` invariants aggregate all field errors in one pass.
- **Negative / Migration:** Applications referencing `Sylin.Koan.Data.Hygiene` remove that package reference; `Koan.Data.Core` now owns runtime execution directly.

## Coalescence

- **Owners:** `Koan.Data.Abstractions` (`UniqueAttribute`, `HygieneTransform`), `Koan.Data.Core` (`HygienePropertyBag`, `HygieneWriteStamp`, `StorageWritePlan`, `EntityJsonSerialization`, `IndexMetadata`, `MappingIndexCompiler`, `EntityValidationPlan`, `EntityLifecycleBuilder`, `Reason`, `CommandExtensions`), `Koan.Web` (`Answers`, `EntityEndpointService`), and `Koan.Mcp` (`EndpointToolExecutor`, `McpRpcHandler`).
- **Deleted:** `src/Koan.Data.Hygiene/` (`Sylin.Koan.Data.Hygiene`), plus leftover empty directories `src/Koan.Data.Access/`, `src/Koan.Data.SearchEngine/`, and `src/Koan.Scheduling/`.
