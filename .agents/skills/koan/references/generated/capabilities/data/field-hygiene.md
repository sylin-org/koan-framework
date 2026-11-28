---
type: REFERENCE
domain: data
title: "Field hygiene"
audience: [ai-agents, developers]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: reviewed
  scope: docs/capabilities/data/field-hygiene.md - built-in HygieneWriteStamp, [IgnoreStorage] document exclusion, [Unique] 409 refusals, and unified multi-field validation in Koan.Data.Core (DATA-0173)
---

# Field hygiene

Normalize annotated Entity string properties before persistence — trim whitespace, enforce casing —
without touching job code, controllers, or setters.

## You need

| Piece | Package | Note |
|---|---|---|
| Hygiene attributes, `[Unique]`, `[IgnoreStorage]`, and validation | `Sylin.Koan.Data.Core` (built-in via `Sylin.Koan` / `Sylin.Koan.App`, DATA-0173) | No extra package needed — `HygieneWriteStamp` runs automatically on every `Entity` |
| Attribute declarations | `Koan.Data.Abstractions` (already referenced by every Entity app) | `[Trim]`, `[Lowercase]`, `[Uppercase]`, `[Unique]`, `[IgnoreStorage]` |

## The constraint box

> **The constraint:** `HygieneWriteStamp` (priority 50, compiled per Entity type in
> `StorageWritePlan`) normalizes annotated string properties **in place on the entity** before model
> validation and before field encryption — so `[Trim, Required]` trims `"   "` to `""` and rejects
> it at validation, encrypted fields normalize before encryption, and both L2 cache and online
> cutover remain active. Normalization is applied verbatim (`null` stays `null`; empty strings stay
> empty). `ApplyOnRead` is an identity no-op — trimming is irreversible by design, so the normalized
> value IS the value.

## Use it

```csharp
// Usings required for everything below:
using System.ComponentModel.DataAnnotations;
using Koan.Core;                          // AddKoan()
using Koan.Data.Core;                     // Save/Query extensions
using Koan.Data.Core.Model;               // Entity
using Koan.Data.Abstractions.Annotations; // [Trim] / [Lowercase] / [Uppercase]

public class Contact : Entity
{
    [Trim, Lowercase] public string Email { get; set; } = "";
    [Trim, Required] public string DisplayName { get; set; } = "";
    [Trim, Uppercase] public string Region { get; set; } = "";
}

var contact = new Contact { Email = "  Ada@Example.COM ", DisplayName = "  Ada  ", Region = " eu " };
await contact.Save(ct);
// HygieneWriteStamp normalized Email, DisplayName, and Region in place before validation and encryption:
// contact.Email == "ada@example.com", contact.DisplayName == "Ada", contact.Region == "EU"
// Saving DisplayName = "   " trims to "" in place first, so [Required] rejects it during validation.

// Reload fresh by Id (static Get on the Entity):
var stored = await Contact.Get(contact.Id, ct);
// stored.Email == "ada@example.com" — both the in-memory instance and persisted record hold the normalized text.
```

## Route by need

| Need | Use |
|---|---|
| Strip leading/trailing whitespace | `[Trim]` |
| Enforce invariant lowercase (emails, slugs, keys) | `[Lowercase]` |
| Enforce invariant uppercase (region codes, country codes) | `[Uppercase]` |
| Combine (trim then case) | stack attributes: `[Trim, Lowercase]` — trim applies first |
| Reject whitespace-only input | stack `[Trim, Required]` — `HygieneWriteStamp` trims in place before validation |
| Enforce uniqueness with `409 Conflict` refusal | `[Unique]` (compiles to a unique index; `UniqueValueConflictException` becomes `409 unique-value` across REST, `[Command]`, and MCP) |
| Exclude computed/transient properties from JSON & relational storage | `[IgnoreStorage]` (or `[NotMapped]`) — respected by JSON document stores (`Sqlite`, `Mongo`, `Redis`, `Couchbase`) without requiring `[JsonIgnore]` |
| Multi-field validation rules | combine DataAnnotations (`[EmailAddress]`, `[Url]`, `[Phone]`, `[RegularExpression]`, `[MinLength]`, `[Compare]`), `IValidatableObject`, and `Lifecycle.Rule(...)` — all field errors aggregate in one `400` `Problem.Errors` pass |
| Ask about cache or cutover compatibility | `HygieneWriteStamp` is a write-stamp, not a stored-field transform, so L2 cache and online cutover stay active |

## Do not, at this level

- Do not assume the caller's instance stays unnormalized — `HygieneWriteStamp` normalizes annotated properties in place before validation and persistence.
- Do not annotate non-`string` properties with `[Trim]`/`[Lowercase]`/`[Uppercase]` — non-writable, indexer, or non-string properties are skipped silently at scan time.

## Read next

- [Entity capability hooks](entities.md) — the full hook map around `Entity`
- Design record: [DATA-0173](../../decisions/DATA-0173-core-hygiene-stamps-unique-refusals-and-unified-validation.md)
