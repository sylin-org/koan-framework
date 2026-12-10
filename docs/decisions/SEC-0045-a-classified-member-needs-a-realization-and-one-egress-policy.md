---
id: SEC-0045
slug: a-classified-member-needs-a-realization-and-one-egress-policy
domain: Security
status: Accepted
date: 2026-12-09
title: A classified member needs a realization, is found wherever it is nested, and leaves through one egress policy
related:
  - SEC-0041
  - ARCH-0137
  - DATA-0109
---

# SEC-0045: A classified member needs a realization, is found wherever it is nested, and leaves through one egress policy

## Context

SEC-0041 made field sensitivity one declaration and said every pillar enforces it. Three gaps remain
between that sentence and the code.

1. **No realization, no signal.** `[Classified]`, `[Pii]` and `[Secret]` live in
   `Koan.Data.Abstractions`. Encryption at rest is contributed by `Koan.Classification`. When that
   package is not referenced, `StorageFieldTransformPlan` compiles empty and the value is stored in
   the clear. Nothing warns, and no fact records it.

2. **Only top-level strings are seen.** `ClassifiedPropertyBag` walks the Entity's own members. A
   classified member on a nested object or a collection element is not a member of the descriptor,
   so it is neither encrypted nor refused. The only component that walks nested types is
   `FieldAccess.Describe`, in `Koan.Web`.

3. **Each egress asks a different question, and some ask none.** REST asks `IsWireReadDenied`. AI
   asks `IsNeverForAi`. MCP, vector metadata and search ask only whether `[Privileged]` is present,
   by reflection, at the top level. Transport, Events, the outbox, job payloads and step checkpoints
   serialize with plain wire options and consult nothing.

The scope pillars already solved the first gap for themselves: `ScopeParticipation.Verify`
(ARCH-0137) refuses a host in which an active dimension has a declared participant and no
realization, and names the correction.

**The business sentence:** mark a field sensitive once, and it is either protected everywhere the
framework carries it or the application is told at start that it cannot be.

## Decision

1. **A declaration that demands encryption needs a realization, in Production.** At start, if any
   Entity carries a member whose `FieldPolicy.EncryptAtRest` is true and no field-transform
   contributor is registered, the value would be stored in the clear. That is a convenience risky
   only in Production, so it is a `KoanMagic` passed to `KoanEnv.Gate.Enforce` (ARCH-0128,
   ARCH-0154): Production posture refuses the host unless consent is given, and a lower environment
   starts and announces it once. The refusal and the notice name the Entity, the member and the
   correction (reference `Sylin.Koan.Classification`, or declare the member `[Privileged]`).

   *Amended 2026-12-09, on the owner's ruling, before any release.* The first text refused the host
   in every environment. Implemented that way it stopped every host that uses `[Pii]` or `[Secret]`
   for redaction alone, in development and test as well, which is the functionality block ARCH-0128
   was written to end.

2. **The descriptor owns the walk.** `EntityDescriptor` folds field policy for nested object members
   and collection element types, once, and exposes them as policy-bearing paths. `FieldAccess`
   consumes that instead of walking on its own. `ClassifiedPropertyBag` receives nested string paths
   and transforms them. A classified member the transform cannot reach (a non-string, a dictionary
   value) is refused at descriptor build, as a non-string top-level member already is.

3. **One question, asked by every egress.** `FieldPolicy` gains `MayLeave(Egress)`, with a closed
   set: `Wire`, `Agent` (MCP and AI inputs), `Index` (vector metadata and search text), `Message`
   (Transport, Events, outbox, job payloads, checkpoints), `Cache`. `IsWireReadDenied` and
   `IsNeverForAi` become two of its answers. The consumers that re-resolve attributes by reflection
   (`McpFieldPolicy`, `VectorFilterableMetadata`, `EntityUnderstandingExtensions`) read the folded
   `EntityMember.Policy`.

4. **A message carries a classified member in its stored form.** `Message` egress serializes the
   Entity through the same field transform as storage, so an encrypted member travels as ciphertext
   and a receiver with the key ring reads it. A `WriteOnly` member with no encryption is omitted.
   `entity.ToJson()` keeps its meaning (plain wire options) for application code; the framework's
   own message paths stop calling it.

5. **A local key ring that fails to load stays failed.** A key provider that cannot read its ring
   does not mint a replacement over it. This is recorded here because it is the same guarantee: a
   protected value stays recoverable.

## Consequences

- **Positive:** the guarantee SEC-0041 states becomes checkable at start, and its coverage stops
  depending on which pillar a value passes through.
- **Positive:** vector facets, search text and agent inputs stop disagreeing about what "sensitive"
  means, because they stop deciding.
- **Breaking:** an application that declares `[Secret]` without referencing Classification stops
  starting in Production posture. That is the intent. In a lower environment it starts, stores the
  value in the clear, and says so once. An application with a classified member on a nested
  dictionary value is refused until it reshapes the member.
- **Risk:** point 4 assumes every node that receives a message shares the key provider. A mesh whose
  nodes hold different key rings cannot read each other's classified members. The implementation
  card must confirm the provider model before choosing between ciphertext and omission; omission is
  the fallback and loses data on the receiving side by design.
- **Migration:** nested members encrypted from now on are plaintext in existing rows. The transform
  already tolerates plaintext on read; a re-save encrypts. This must be stated in the package
  README.

## Coalescence

- **Owner:** `Koan.Data.Abstractions` (`FieldPolicy`, `Egress`), `Koan.Data.Core`
  (`EntityDescriptor` walk, start check), `Koan.Classification` (transform over paths).
- **Closest pattern:** the local-custody gate in `ClassificationModule.Start` (`KoanEnv.Gate.Enforce`) for the start check.
- **Deletes:** the recursive walk in `FieldAccess.Describe`; three reflection re-resolvers.

## References

- SEC-0041; ARCH-0137.
