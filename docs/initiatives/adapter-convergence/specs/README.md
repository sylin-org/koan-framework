---
type: GUIDE
domain: data
title: "Layer specs: method and template"
audience: [maintainers, architects, ai-agents]
status: draft
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: template for the layer specs that implement ARCH-0151; a spec is a proposal until the owner accepts it
---

# Layer specs: method and template

A layer spec says what one layer of an adapter chain owns and what it asks of the adapters beneath it. It is
the design that [ARCH-0151](../../../decisions/ARCH-0151-adapter-layers-publish-tools-and-specs.md) calls for,
written from the facts in the [inventory](../inventory/README.md). Nothing here is implemented, and no code
changes until the owner accepts the spec.

The measure of a good spec: **an adapter beneath it contains only what its store alone can say, and the layer
has few parts, each of which removes a copy from several adapters.** A part that serves one adapter is not a
layer part.

## Chain

```
core adapter layer      memo, node graph, init pipeline, routes, probe, HTTP, credentials, names   -> core.md
  data                  entity catalog, operations, capabilities, scope, query path,       -> data.md
                        filter walk, stored body, index plan
    relational          SQL plan, dialect, schema orchestration                           -> relational.md
      Npgsql            shared driver layer for PostgreSQL and CockroachDB
    (document)          no layer: its parts are data tools                                -> document.md
    (key-value)         no layer: a key-value store implements the data mandates only     -> key-value.md
    vector              search orchestration, similarity                                  -> vector.md
      search engine     Elasticsearch and OpenSearch
  AI                    verbs, model catalog, election, stream assembly, usage, media      -> ai.md
      OpenAI wire, CLI
  storage               key grammar, range and not-found meaning, stream transfer          -> storage.md
  cache                 record codec, expiry arithmetic, tags, namespace                   -> cache.md
  messaging             lanes, settlement, redelivery, inbox, envelope signing             -> messaging.md
  (auth)                not an adapter family: consumes core parts                         -> auth.md
```

A family with no layer still has a page: it says what each adapter keeps, which capabilities it implements,
and which specs it owes.

A rule belongs to the highest layer where every adapter beneath needs it. A family spec never restates a
parent's rule; it says "from data" and adds only what its family needs.

## Rules for a spec

- **Evidence.** Every part cites the inventory row or source `path:line` that shows the copies it removes.
  A part with no evidence is cut.
- **Names.** Use the type that exists today where one exists, and say so. Mark a new type `(new)`. Names of new
  types are proposals.
- **Mandate or capability.** A mandate is meaning, the same on every adapter, and is a required member or a
  spec every adapter runs. A capability is an interface an adapter may implement. For each capability say
  whether it is a mechanism (the framework does the work when it is absent) or a guarantee (a contributor
  supplies it, or the framework proceeds with a warning), and name the fallback.
- **Limits are members.** A partial limit (largest batch, longest identifier, which key types) is a member of
  the capability interface or of the adapter's declared data. No flags, no tokens.
- **Adapters receive values.** An adapter never reads ambient state, never builds a name, never builds an
  escaped literal, and never constructs serializer options. If the spec leaves one of these in an adapter, it
  says why.
- **Decide.** Where the inventory shows adapters disagreeing, the spec picks the behaviour and says which
  adapters change. "To be decided" is allowed only under Open questions, with the options.
- **No defect list.** A defect disappears because the layer owns the rule. Do not list fixes.

## Template

1. **Scope and chain** — the adapters beneath, and the parent spec.
2. **What an adapter is, after** — the members a thin adapter implements, as a short code-shaped sketch, and
   the merged irreducible list per adapter from the inventory.
3. **Mandates** — required members; then behaviours, each with the spec that proves it.
4. **Capabilities** — table: interface, kind, members that carry limits, fallback, adapters that have it.
5. **Tools** — what the layer implements once: name, what it replaces (copies and lines, from the inventory),
   what the adapter still supplies.
6. **Contribution points** — where a cross-cutting module takes part, and what it receives.
7. **Initialization steps** — the steps this layer adds to each tier (compose, reach, validate, provision,
   verify).
8. **Catalog slot** — what this layer stores on the source binding and on the variant.
9. **Specs** — mandate specs (every adapter), capability specs (bound to the interface), fallback specs.
10. **Removed** — types and members deleted.
11. **Order of work** — by capability dependency: what must exist in the layer before each adapter can be
    rebuilt, and which two adapters prove the layer first.
12. **Open questions** — each with options and a recommendation.

At most 350 lines. Tables over prose.
