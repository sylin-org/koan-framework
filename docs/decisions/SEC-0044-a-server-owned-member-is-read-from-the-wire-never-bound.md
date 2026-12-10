---
id: SEC-0044
slug: a-server-owned-member-is-read-from-the-wire-never-bound
domain: Security
status: Accepted
date: 2026-12-09
title: A server-owned member is shown on the wire and never bound from it
related:
  - SEC-0041
  - SEC-0042
  - SEC-0043
  - ARCH-0143
---

# SEC-0044: A server-owned member is shown on the wire and never bound from it

## Context

Some members of an Entity are facts the server established, which a client may see and must not
choose: the key and container of a stored object, the lineage and source of a canonical record, the
state of an Entity that has a state machine. Today each is an ordinary settable property. A request
body binds them like any other, and the code downstream trusts what it finds:

- storage clean-up removes the object a reference names;
- Canon adopts a supplied identity and treats a supplied source as authoritative;
- the state machine accepts a state change that follows a declared edge, and checks the edge's
  `access` only on the transition route.

SEC-0041 gave a member one sensitivity declaration (`[Privileged]`, `WirePolicy`) and enforced it on
the way out. Its three policies are all about reading: `Authorized`, `WriteOnly`, `Redact`. Nothing
says "readable, not writable". `FieldAccess` already runs where wire input is bound (the MVC input
formatter, PUT, PATCH, merge patch, MCP `RequestTranslator`, forms) and already refuses a member the
caller may not write. It has no source of truth for a member no caller may write.

**The business sentence:** a value the server set stays the value the server set, whichever route
the request arrives on.

## Decision

1. **`WirePolicy.ServerOwned` joins the SEC-0041 hierarchy.** It is read like `Authorized` and is
   never bound from wire input. `FieldPolicy` gains `IsWireWriteDenied`. The declaration is
   `[ServerOwned]` on a member, or is folded by the framework for the cases in point 4.

2. **`FieldAccess` is the one enforcer.** `Prepare` treats a server-owned member as unwritable for
   every caller. On wire input:
   - an absent value keeps the stored one;
   - a value equal to the stored one is accepted, so a client may round-trip what it read;
   - a differing value, or any value on create, is refused with the ARCH-0143 shape naming the
     member.
   The rule "a type with no conditional members skips the guard" counts a server-owned member as
   conditional.

3. **Trusted code is unaffected.** `Save()` from application or framework code sets the member
   freely. The policy governs the wire, which is where an untrusted value arrives. The storage
   serializer does not consult it.

4. **The framework folds the policy where it owns the meaning**, so an application declares
   nothing:
   - `BlobRef.Key`, `Container`, `Provider`, and the same members on `StorageEntity`;
   - `CanonEntity.Metadata`, and `Id` on a Canon intake route (identity is resolved by match keys);
   - the state member of any Entity that declares `Lifecycle.States(...)`.

5. **A state member moves only through its transition.** Because the state member is server-owned
   on the wire, a PUT, PATCH or upsert cannot change it. The transition route sets it, after the
   rule's `access` is judged (SEC-0043 point 5). `ValidateBeforeUpsert` keeps its structural check
   for in-process saves.

6. **A Canon arrival's source is the caller, not a header.** The source a `Keep.From` rule weighs is
   resolved from the admitted principal through a mapping the application declares. A request does
   not name its own authority, and tags a request supplies are recorded as supplied, not as lineage.

## Consequences

- **Positive:** three defects with one cause get one mechanism, in the component that already owns
  wire admission. Storage clean-up, Canon matching and the state machine need no defensive checks of
  their own, because the untrusted value never reaches them.
- **Positive:** MCP, forms and SSE inherit it, since they already bind through `FieldAccess`.
- **Negative:** `FieldAccess` needs the stored value on update paths to tell "unchanged" from
  "changed". PUT and PATCH already load it; create has none, so create refuses any supplied value.
- **Breaking:** a client that sets `Status` by PUT on an Entity with a state machine is refused and
  must call the transition. A client that posts a Canon record with its own `Id` is refused.
- **Open design point:** a `[Timestamp]` set-once member has the same property (a client-supplied
  non-zero value survives). Folding it into this policy is likely right and is left to the
  implementation card to confirm against existing specs.

## Coalescence

- **Owner:** `Koan.Data.Abstractions` for the declaration (`WirePolicy`, `FieldPolicy`),
  `Koan.Web/Authorization/FieldAccess` for enforcement.
- **Closest pattern:** SEC-0041 `WirePolicy`; `PatchApplicators` refusing identity and family-shape
  members. The latter is absorbed: identity on patch becomes one case of a server-owned member.
- **Not chosen:** a check in `EntityInterceptorPipeline`. It sees every write and knows neither the
  caller nor whether a value came from the wire. Adding both to the data plane to serve a wire rule
  would put the decision in the wrong layer.
- **Not chosen:** init-only or internal setters on `BlobRef`. Storage hydration needs to set them,
  and the wire and storage serializers would diverge by convention instead of by policy.

## References

- SEC-0041 (the field-policy hierarchy this extends).
- SEC-0043 (admission; Canon intake needs both).
