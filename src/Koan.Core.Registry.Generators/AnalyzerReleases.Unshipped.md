; Unshipped analyzer rules for Koan.Core.Registry.Generators

### New Rules

Rule ID | Category | Severity | Notes
---|---|---|---
KOAN001 | Koan.Data | Warning | [Index] and [Searchable] cannot be applied to [Classified], [IgnoreStorage], or [NotMapped] properties.
KOAN002 | Koan.Classification | Warning | [Classified] requires a readable and writable non-init string property.
KOAN003 | Koan.Data | Warning | [Parent] target type must implement Koan.Data.Abstractions.IEntity.
KOAN004 | Koan.Data | Warning | [Timestamp] and [Parent] cannot be combined with [IgnoreStorage], [NotMapped], or [Classified].
KOAN005 | Koan.AI | Warning | [Understand<T>] requires an accessible writable non-init property assignable from T.
KOAN006 | Koan.Classification | Warning | [Classified] properties cannot be referenced in [Prompt] templates or prompt interpolations without [AllowClassifiedAi].
KOAN007 | Koan.AI | Warning | [Understand<T>] cannot target object/dynamic or declare public readable object/dynamic properties.
KOAN008 | Koan.AI | Warning | [Tools<T>] target entities implementing IEntity must carry [Mcp] or [McpEntity].
KOAN009 | Koan.AI | Warning | [Prompt] and [Embed]/[Embedding] templates must reference valid public readable properties on their target type.
KOAN010 | Koan.Data | Warning | [Version]/[ConcurrencyToken]/[ConcurrencyCheck] allows at most one property of type long, int, or string with both getter and setter.
KOAN011 | Koan.Data | Warning | Entities cannot declare __koan_type or public properties differing only by case.
KOAN012 | Koan.Classification | Warning | [Embedding]/[Embed] Template and Properties cannot reference [Privileged]/[Classified] without [AllowClassifiedAi], or [Secret] unconditionally.
KOAN013 | Koan.Classification | Warning | Properties cannot combine [Privileged] directly with [Classified], or [Classified] with [IgnoreStorage]/[NotMapped].
KOAN014 | Koan.Data | Warning | [Ttl] requires a property of type DateTimeOffset, DateTimeOffset?, DateTime, or DateTime?.
KOAN015 | Koan.Data | Warning | [Parent] with OnDelete = DeleteBehavior.SetNull requires a nullable foreign key property.
KOAN016 | Koan.Data | Error | [RenamedFrom] prior name cannot be empty, match an existing property, or duplicate another property's alias.
KOAN0002 | Koan.Semantics | Error | Semantic contributions require a concrete KoanModule.
KOAN0003 | Koan.Semantics | Error | A Koan assembly has exactly one concrete activation module.
KOAN0004 | Koan.Data | Error | Entity family variants close the generated root companion over themselves.
KOAN0005 | Koan.Data | Error | Entity family variants remain accessible to generated discovery code.
KOAN0006 | Koan.Data | Warning | Generated code cannot reach an Entity identity setter declared on a generic or inaccessible type.

### Removed Rules

Rule ID | Notes
---|---

### Changed Rules

Rule ID | Old Category | New Category | Old Severity | New Severity | Notes
---|---|---|---|---|---
