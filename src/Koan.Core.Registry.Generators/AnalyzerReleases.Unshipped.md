; Unshipped analyzer rules for Koan.Core.Registry.Generators

### New Rules

Rule ID | Category | Severity | Notes
---|---|---|---
KOAN001 | Koan.Data | Warning | [Index] and [Lexical] cannot be applied to [Classified], [IgnoreStorage], or [NotMapped] properties.
KOAN002 | Koan.Classification | Warning | [Classified] requires a readable and writable non-init string property.
KOAN003 | Koan.Data | Warning | [Parent] target type must implement Koan.Data.Abstractions.IEntity.
KOAN004 | Koan.Data | Warning | [Timestamp] and [Parent] cannot be combined with [IgnoreStorage], [NotMapped], or [Classified].
KOAN0002 | Koan.Semantics | Error | Semantic contributions require a concrete KoanModule.
KOAN0003 | Koan.Semantics | Error | A Koan assembly has exactly one concrete activation module.
KOAN0004 | Koan.Data | Error | Entity family variants close the generated root companion over themselves.
KOAN0005 | Koan.Data | Error | Entity family variants remain accessible to generated discovery code.

### Removed Rules

Rule ID | Notes
---|---

### Changed Rules

Rule ID | Old Category | New Category | Old Severity | New Severity | Notes
---|---|---|---|---|---
