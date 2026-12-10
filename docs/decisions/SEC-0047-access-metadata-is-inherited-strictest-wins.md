---
id: SEC-0047
slug: access-metadata-is-inherited-strictest-wins
domain: Security
status: Accepted
date: 2026-12-10
title: Access metadata is inherited by one law, strictest wins, and an Entity family has one gate
related:
  - SEC-0004
  - SEC-0041
  - SEC-0044
  - SEC-0045
  - SEC-0046
  - DATA-0109
---

# SEC-0047: Access metadata is inherited by one law, strictest wins, and an Entity family has one gate

## Context

Koan reads two kinds of access declaration off types: member metadata (`[Privileged]`, `[Classified]` and its forms,
`WirePolicy`, `[ServerOwned]`, `[NotMapped]`/`[IgnoreStorage]`, `[EmbeddingIgnore]`, `[AllowClassifiedAi]`) and type-level
gates (`[Access]` and the floor sugar `[Authorize]`, `[AllowAnonymous]`, `[RequireScope]`). Each was read at its consumer,
and the consumers disagreed about inheritance.

- `MemberInfo.IsDefined(type, inherit: true)` ignores `inherit` for a property. About a dozen readers (embedding and
  search text, vector facets and metadata, analytics, sorting, nested filter paths, storage JSON, MCP input, both OpenAPI
  transformers, the typed client, Canon evidence masking, the AI prompt opt-in) asked it, so an override that left the
  attribute off lost it: a `[Privileged]` base property overridden plainly was no longer masked in Canon evidence, a
  `[NotMapped]` one was persisted, and so on.
- `FieldPolicy.Resolve` read a single `PrivilegedAttribute`, which throws when an override and its base each carry a
  different form, and the descriptor took the nearest one, so a `[Secret]` base overridden with `[Pii]` lost write-only.
- `EntityMember` folded its flags from every declaration and its `Policy` from the nearest one, so a member could be
  flagged `Classified` with a policy that did not encrypt it.
- `[Privileged]` and `[Classified]` were single-use, so the runtime (and the generator, which mirrors it) dropped a base
  declaration whenever an override restated the same attribute: `[Privileged(Wire = Redact)]` overridden with
  `[Privileged]` reopened the wire.
- `PrivilegedAttribute.EncryptAtRest` was virtual, so a custom subclass could claim or deny encryption apart from being a
  `[Classified]`.
- A member that hides a base member of the same name (`new string Ssn` over a `[Classified] string Ssn`) is a different
  CLR member, so neither `GetCustomAttributes(inherit: true)` nor the descriptor (which picks the most derived property of
  a name) saw the base's declaration: the field stored and sent under that name resolved open.
- `AccessGateCache.Compile` read `[Access]` with `inherit: true`, which takes the nearest declaration: a derived
  `[Access(read: "anyone")]` opened what its base's `[Access(read: "is:admin")]` closed, and a family variant's own
  `[Access]` gave the variant a second gate while its rows live in the root's store. The floor sugar had the same hole:
  `[AllowAnonymous]` was read with `inherit: true` and checked first, so a root's `[AllowAnonymous]` opened read, write
  and remove that its abstract base's `[Authorize(Roles = "admin")]` closed, and an inherited `[AllowAnonymous]` opened a
  root's own `[Authorize]`.

Three further points were checked: a severity preference about classified realizations (the `ClassifiedRealization` boot gate
already refuses that host), a missing test, and two registrations each gated on its own; none is a defect, and this record
changes nothing there.

**The business sentence:** a declaration on a base type or an overridden property is never undone by what derives from
it, and an Entity family is guarded once.

## Decision

1. **Members: one fold, strictest wins.** `MemberFacts` (Koan.Data.Abstractions) folds a member's declarations into its
   `FieldPolicy` plus its unstored, embedding-ignored and AI opt-in facts. Privileged when any declaration says so,
   encrypted at rest when any is a `ClassifiedAttribute`, and the most restrictive `WirePolicy` (`Authorized` <
   `ServerOwned` < `Redact` < `WriteOnly`); a server-owned declaration keeps `IsServerOwned`; the category is the nearest
   classification's. `MemberFacts.Of(MemberInfo)` reads `Attribute.GetCustomAttributes(member, inherit: true)`, which
   walks a property's override chain; `MemberFacts.Of(IEnumerable<Attribute>)` is the pure fold. A member that hides a
   public base property of the same name keeps that property's sensitivity (`[Privileged]`, `[Classified]` and its forms,
   their wire policy, `[ServerOwned]`): `MemberFacts.HiddenDeclarations(member)` finds the hidden properties and
   `MemberFacts.Of(declarations, hidden)` folds only their sensitivity, since whether the new member is stored, embedded or
   opted in to AI is its own declaration. The reflective descriptor build passes them to `EntityMember`, and the generated
   registration emits them (`hiddenDeclarations:`) from the same walk over the symbols, so both build paths agree.
2. **Every reader asks it.** `EntityMember` takes its `Policy` and its access flags (`Privileged`, `Classified`,
   `ServerOwned`, `Ignored`, `EmbeddingIgnored`) from the same fold, so they cannot disagree. `FieldPolicy.Resolve` is the
   fold's policy, and every reader of a member that is not an Entity's (nested types, DTOs, OpenAPI, MCP, AI, analytics,
   vector, Canon, relational paths, storage JSON) calls it instead of `IsDefined`. `FieldPolicy.Of(...)` is removed.
3. **Sensitivity declarations are multi-use.** `[Privileged]`, `[Classified]`, `[Pii]`, `[Phi]`, `[Pci]` and `[Secret]`
   declare `AllowMultiple = true` each (the runtime reads an attribute's usage from the attribute type itself), so a
   restated declaration on an override no longer hides its base's, for the reflective build and the generated
   registration alike.
4. **Encryption is what `[Classified]` is.** `PrivilegedAttribute.EncryptAtRest` is removed; `FieldPolicy.EncryptAtRest`
   is true exactly when a `ClassifiedAttribute` is among the declarations. `[AllowClassifiedAi]` implements the new
   `IAllowClassifiedAiAttribute` marker so the fold sees it without naming Koan.AI.
5. **Types: one owner per family.** `AccessGateCache.Compile(Type)` reads its declarations from the Entity family root
   (`EntityDescriptor.RootType`), else from the type itself (a non-Entity, an open generic, a descriptor the data layer
   refuses). It walks from that owner up the base chain and reads each type's own declaration (`inherit: false`): its
   `[Access]` for the actions it names over its own lowered floor sugar for the rest. The types' declarations combine per
   action with the cache's existing `Both()`, so every declaration holds, whether a type says it with `[Access]` or with
   `[AllowAnonymous]`, `[Authorize]` or `[RequireScope]`; an `[AllowAnonymous]` lowers to an anyone bag, and `Both()` of
   anyone and a base's requirement is the requirement. A variant's gate is its root's. A type below its root
   that declares `[Access]`, `[Authorize]`, `[AllowAnonymous]` or `[RequireScope]` of its own is refused with an
   `AccessGateException` naming the root; `AccessGateRegistrar.Validate` aggregates it at boot and now discovers
   `[AllowAnonymous]` on an Entity as well.

`[Mcp]` exposure (the design's third part: family-root-owned, read without inheritance) is deferred and unchanged by this
record.

## Consequences

- **Positive:** one rule per kind of declaration, at one owner; a reader added later asks the fold or the compile and
  cannot read inheritance differently.
- **Breaking:** a derived `[Access]` or `[AllowAnonymous]` can no longer open what its base closed, with `[Access]` or
  with floor sugar, and an inherited `[AllowAnonymous]` no longer opens a type's own `[Authorize]`. An application that
  relied on it moves the looser value to the base or narrows the base's.
- **Breaking:** a member that hides (`new`) a sensitive base member is sensitive too. Rename the new member if it really
  holds different, open data.
- **Breaking:** a family variant's own `[Access]` (or floor attribute) stops the host at start, naming the root. Move the
  declaration to the root; a variant that needs a stricter coarse gate states it in an `EntityAccess<TVariant>`
  realization, which keeps its precedence:

  ```csharp
  public sealed class AnimeAccess : EntityAccess<Anime>
  {
      protected override ActionGate WriteGate => Gate.Is("admin");
  }
  ```

- **Breaking:** an override keeps its base's sensitivity, wire policy, storage exclusion, embedding exclusion and AI
  opt-in; restating `[Privileged]` on an override no longer reopens a `Redact` or `WriteOnly` base. Remove the base
  declaration if the override must really be looser.
- **Breaking:** a custom `PrivilegedAttribute` subclass that overrode `EncryptAtRest` no longer compiles. Derive from
  `ClassifiedAttribute` to encrypt at rest, or from `PrivilegedAttribute` for plaintext.
- **Breaking:** `FieldPolicy.Of(PrivilegedAttribute?)` and `FieldPolicy.Of(PrivilegedAttribute?, ServerOwnedAttribute?)`
  are removed; call `MemberFacts.Of(declarations).Policy` or `FieldPolicy.Resolve(member)`.
- **Unchanged:** within one type the floor sugar keeps ASP.NET's precedence (`[AllowAnonymous]` beside `[Authorize]` on
  the same type opens it), and that type's explicit `[Access]` still takes precedence over its own floor for the actions
  it names. An Entity whose chain declares on one type only compiles exactly as before.

## Rejected

- **An analyzer or an architecture spec banning `IsDefined`.** It is a check at the consumers, not a rule held by shape,
  and it misses reflection a later reader writes. The fold is the one owner.
- **Evaluating a variant's own `[Access]` per row.** It makes `[Access]` two-owner within one store and costs a per-row
  evaluation; the family root owns the gate and a realization covers a variant that must differ.
- **Nearest-declaration-wins (the .NET default).** It lets a subclass loosen what its base declared, which is the defect.
- **Refusing a member that hides a sensitive base member.** It would be one more boot refusal for a rename the author
  may not own (the base can come from a package); carrying the base's sensitivity is the strictest reading and costs
  nothing at run time.
- **Ordering `[Access]` above every floor across the chain.** A root's `[Access]` would then open what a base's
  `[Authorize]` closed; precedence between the two holds only within the type that declares both.
- **Walking the override chain by hand in each reader.** Multi-use declarations let the standard
  `GetCustomAttributes(inherit: true)` and the generator's mirror of it carry every level, so neither build path needed a
  second walker.

## References

- SEC-0004 (gate, constrain, project); SEC-0041 (privileged field policy); SEC-0044 (server-owned members); SEC-0045
  (one egress policy); SEC-0046 (closed until declared); DATA-0109 (Entity families and roots).
