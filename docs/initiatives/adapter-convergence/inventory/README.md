---
type: GUIDE
domain: data
title: "Adapter inventory: method and questionnaire"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: method for the read-only inventory that precedes the layer specs of ARCH-0151; the answers live in the
    sibling files and are only as good as the evidence each row cites
---

# Adapter inventory: method and questionnaire

The inventory answers one question per adapter and operation: **what does this adapter do, and whose code does
it?** It is the input to the layer specs of
[ARCH-0151](../../../decisions/ARCH-0151-adapter-layers-publish-tools-and-specs.md). It records facts. It does not
decide what becomes shared, and it does not look for defects; those are in [FINDINGS](../FINDINGS.md).

The goal behind it: adapters that contain only what their store alone can say, over layers with few, valuable
parts.

## Roles

| Role | Model | Does |
|---|---|---|
| Worker | Haiku; Sonnet for an adapter over 2,500 lines or a redo | Reads one adapter and answers the questionnaire into `raw/<family>-<adapter>.md` |
| Manager | Opus, medium effort | Assigns workers, spot-checks, merges the answers into `<family>.md` |
| Consultant | the session that started the managers | Reads the family files, checks a sample, writes the layer specs with the owner |

## Rules for everyone

- Read-only. No source, test, project or documentation file changes except the inventory files named here.
  No build, no test run, no commit, no branch.
- Source is the truth. Adapter `README.md` and `TECHNICAL.md` files may be stale; do not answer from them.
- Every answer cites a repo-relative `path:line`. An answer without evidence is `UNSURE`.
- `UNSURE` is a good answer. A guess is a defect in the inventory.
- No recommendations in worker reports. No design decisions in manager reports; candidates only.

## Worker instructions

Read every `.cs` file under the one adapter directory you were given. Do not read other adapters. Do not read
the shared layers, with two exceptions: to confirm which assembly a type you saw called belongs to, and, when
the adapter's repository inherits a shared base, to read that base's member signatures so an inherited
operation is answered `SHARED(Base.Member)` and not `UNSURE`. Answer every question
that applies to your family, in order, one table row each:

```
| Q | Code | Where | Note |
```

**Code** is exactly one of:

| Code | Meaning |
|---|---|
| `SHARED(Type.Member)` | The adapter calls or inherits framework code defined outside its own directory. Name it. |
| `OWN(n)` | The adapter implements it itself; `n` is the approximate line count. |
| `MIX` | Both. Name the shared part and size the own part in the note. |
| `ABSENT` | The concept applies to this store and the adapter does not do it. |
| `N/A` | The concept does not apply to this store. |
| `UNSURE` | You could not establish it from the source. Say what you looked for. |

**Where** is the single most telling `path:line`. **Note** is at most 25 words of fact: the mechanism, the
limit, the value returned. No opinions.

Write the report to `docs/initiatives/adapter-convergence/inventory/raw/<family>-<adapter>.md`, at most 160
lines: a first line with the adapter name, directory and total `.cs` lines, then the table, then section G as
bullets. Reply to your manager with one line: the file path and the count of `UNSURE` rows.

## Questionnaire

| Family | Sections |
|---|---|
| Relational, document, key-value | A to G |
| Vector | A, D, E, F, G, V |
| AI | A, E, F, G, I |
| Storage | A, D, E, F, G, S |
| Cache | A, D, E, F, G, K |
| Messaging | A, D, E, F, G, M |
| Auth | A, E, F, G, W |

In A to F, read "repository" as the adapter's main type and "container" as whatever the store calls its unit
(bucket, queue, index, model). A row that does not apply is `N/A`.

### A. Shape

- **A1** Every type over 100 lines: name, lines, base class, interfaces. One row per type.
- **A2** The repository type's base class and the members it overrides. Same for the factory or adapter type.
- **A3** Koan capability interfaces implemented (`I*Repository` and similar), and by which type.
- **A4** Capability declared by value instead of by type: every `Supports*` property, `Describe(...)` entry
  and capability `[Flags]` value the adapter sets, with the value.

### B. Writes

- **B1** Save one entity: native upsert statement, or read then write?
- **B2** Insert-only and duplicate key: what is returned or thrown.
- **B3** Save many: native bulk call or loop; chunk size; atomic or not; per-item outcome reported or not.
- **B4** Delete one, delete many by id, delete by predicate, delete all: one row each.
- **B5** Conditional write (`ReplaceIf`, `DeleteIf`, version fence): native compare-and-set, or read then write?
- **B6** Transaction or unit of work: supported? How is the session carried to each call?
- **B7** Key generation: which key types, and who generates the value (store, adapter, framework).
- **B8** Expiry or TTL: native, swept, or absent.

### C. Reads

- **C1** Get by id; get many by ids, including how a large id set is chunked.
- **C2** Filter translation: where predicate becomes store query; a filter the store cannot answer throws,
  falls back to memory, or is silently partial?
- **C3** Filter meaning: equality with null, not-equal over missing or null fields, string case sensitivity.
- **C4** Sort: pushed down or in memory; identity tie-break; where nulls order.
- **C5** Paging: offset, keyset or cursor; default and maximum page size, and who enforces them.
- **C6** Streaming (`AllStream`, `QueryStream`): native cursor, paged loop, or rejected.
- **C7** Count, exists, aggregates.
- **C8** Projection or partial read.
- **C9** Raw query escape hatch.
- **C10** Text or lexical search.

### D. Names and text

- **D1** Storage name (table, collection, key prefix): who computes it; any change the adapter makes after
  (case, truncation, hashing, prefix).
- **D2** Secondary names (index, sequence, constraint, alias): who builds each, and the pattern.
- **D3** Identifier quoting or escaping function: own or shared.
- **D4** Values in query text: always parameters? Every place a value is concatenated.
- **D5** Field path or JSON path for nested members and dictionary keys: who builds it.
- **D6** Any `Replace`, regex or string surgery on finished query text.

### E. Schema and lifecycle

- **E1** Container provisioning: what triggers it (startup, first use), and the steps (create, alter, validate).
- **E2** Index creation: kinds supported; on failure does it throw, log or ignore?
- **E3** Validation of a container that already exists.
- **E4** Readiness and health: the probe, and the base class used.
- **E5** Every cache or memo the adapter holds: what, key, bounded or not, invalidation.
- **E6** Connection or client lifetime, pooling, retry policy.

### F. Cross-cutting

- **F1** Scoping: every place the adapter itself reads ambient context (`EntityContext`, tenant, partition,
  source) or applies scoping (a filter, a key prefix, a name particle), as opposed to receiving a finished
  value.
- **F2** Managed fields, field transforms, soft delete, classification: anything the adapter handles itself.
- **F3** Serialization: the serializer, where its options come from, own converters.
- **F4** Failure mapping: how a native error becomes a Koan exception; any matching on message text.
- **F5** Options binding, connection resolution, discovery, the meaning of `auto`.
- **F6** Logs, facts and provenance emitted; any connection string, credential or upstream body in them.
- **F7** Direct environment reads (`IsDevelopment`, `IsProduction`, environment variables).

### V. Vector only

- **V1** Upsert: batch size and chunking.
- **V2** Search: the nearest-neighbour call; `topK` limits; metrics supported; the formula from native score to
  the similarity returned.
- **V3** Metadata filter: operators translated; null, missing-key and array meaning; an unsupported operator
  throws, or is answered approximately?
- **V4** Metadata value normalisation: the same on write and on filter?
- **V5** Embedding dimension validation; index type and parameters.
- **V6** Hybrid or lexical search.
- **V7** Delete by id and by filter.
- **V8** HTTP or driver client: where it is created, timeout, which verbs are retried.
- **V9** Write visibility: does a search after a write wait for the index (refresh, consistency level)?

### I. AI only

- **I1** Operations offered, one row each: chat, stream, embeddings, structured output, tool calls, vision or
  attachments, image generation, model listing.
- **I2** Request building: messages and parts to the vendor shape; system prompt; how attachments are resolved.
- **I3** Response: the finish-reason vocabulary returned; token usage reported on chat, and on stream.
- **I4** Streaming: transport (SSE, NDJSON, process output), who parses it, what an error event inside a
  successful stream does.
- **I5** Structured output: native schema mode or prompt; what a truncated or refused response returns.
- **I6** Tool calls: mapping both ways, and who owns the loop.
- **I7** Failure: the exception a non-success response becomes, who classifies it, whether the body is logged.
- **I8** HTTP client or process: where it is created, timeout, retry, which calls are retried.
- **I9** Credentials: resolution order, environment variables, treatment of empty or whitespace values.
- **I10** Models: default, catalog, discovery, per-model capability decisions.
- **I11** Concurrency gate or rate limit; for a CLI adapter, process launch and stderr handling.
- **I12** Telemetry: which `AiReceipt` fields the adapter fills.

### S. Storage only

- **S1** Operations, one row each: put, get, ranged or streamed get, exists or head, delete, list, copy or move,
  presigned URL.
- **S2** Key normalisation and validation; containment check.
- **S3** Content type, metadata, ETag or hash.
- **S4** Large objects: multipart, chunking, or buffered in memory.
- **S5** Overwrite and conditional write; atomicity of a write.
- **S6** Not-found and failure mapping.
- **S7** Container provisioning.

### K. Cache only

- **K1** Get, set, remove, exists, and their bulk forms.
- **K2** Expiry: absolute, sliding; native or swept.
- **K3** Tags, invalidation, coherence across instances.
- **K4** Serialization.
- **K5** Stampede protection, single flight, locks.
- **K6** Key building: prefix, scope, hashing.
- **K7** Failure policy: a store failure throws, or is treated as a miss.

### M. Messaging only

- **M1** Publish or send: confirmation, mandatory routing, batching.
- **M2** Consume: acknowledge, reject, requeue, prefetch, concurrency.
- **M3** Topology: names of exchanges, queues, bindings; who provisions them.
- **M4** Envelope, headers, serialization, payload limit.
- **M5** Retry, dead letter, poison messages.
- **M6** Ordering, de-duplication, idempotency.
- **M7** Connection recovery.
- **M8** Signing and ingress trust.

### W. Auth only

- **W1** Flow start: authorization URL, state, nonce, PKCE, and who owns each.
- **W2** Token exchange and validation (signature, issuer, audience); constant-time comparison or not.
- **W3** Claims or user-info mapping to the Koan identity.
- **W4** Provider metadata: discovery and caching.
- **W5** Options and secrets resolution; redirect URI handling.
- **W6** Session, cookie, refresh, sign-out.
- **W7** Failure mapping, and what is logged.
- **W8** Environment gating of a provider that must not exist in production.

### G. What is left

- **G1** Store-specific spelling no sibling could share: statements, driver calls, type mappings. At most 15
  bullets, each with `path:line`.
- **G2** Logic that reads as generic: control flow, validation, policy, chunking, retry, caching. At most 15
  bullets, each with `path:line` and approximate lines.
- **G3** Surprises: dead code, a flag nothing reads, a comment admitting a workaround, a `TODO` or `HACK`.

## Manager instructions

1. Start one worker per adapter, all in one message so they run in parallel. Give each only: this file's
   path, its adapter directory, its family letter set and its output path.
2. While they run, list the family's own shared layer at signature level (types, one line each, with path):
   what the layer already offers. Use search, not a full read.
3. When a report arrives, check three of its rows against the source, chosen from different sections. If one
   is wrong, redo that adapter on Sonnet.
4. Record which shared test-kit bases each adapter's test project derives from (one search under the family's
   test suites).
5. Write `docs/initiatives/adapter-convergence/inventory/<family>.md`, at most 600 lines:

   - **Layer today** — what the shared layer offers, one line per type.
   - **Matrix** — one table per section: questions as rows, adapters as columns, the code in each cell.
   - **Same question, different meaning** — every row where two adapters differ in behaviour and not just
     spelling, with both `path:line`.
   - **Offered and not used** — a shared type some adapters use and others implement themselves.
   - **Irreducible per adapter** — the merged G1 list: what a thin adapter for that store would still contain.
   - **Candidates** — one line each, tagged `mandate`, `capability`, `tool`, `contribution point` or
     `init step` as ARCH-0151 defines them, with the adapters affected. Candidates are observations for the
     consultant, not decisions.
   - **Spec adoption** — adapters by shared spec.
   - **Confidence** — rows spot-checked, adapters redone, every remaining `UNSURE`.

6. End with a message whose first three lines are: the file path; adapters covered and redone; the three
   largest blocks of generic logic found, by lines.
