---
uid: reference.modules.Koan.mcp
title: Koan.Mcp - Technical Reference
description: Model Context Protocol tools, resources, transports, and runtime inspection for Koan applications.
packages: [Sylin.Koan.Mcp]
source: src/Koan.Mcp/
---

## Relationship expansion

MCP entity reads use the shared Web `IEntityEndpointService`; there is no MCP-specific relationship
loader. Related-type visibility, backend negotiation, result/candidate limits, and corrective
rejections therefore match REST. The selected or rejected child-edge strategy is inspectable through
`koan://facts`. Runtime facts are a latest-state snapshot, not an operation history.

The same boundary carries normalized `Filter` access constraints, including `Where(predicate,
partition: "")` counterpart authority, through collection, body-query, keyed and relationship reads.
Counts and per-row access metadata describe the authorized result from that execution. MCP does not
compile a replica predicate or rebuild a second read decision. Unsupported providers and changed read
evidence produce the shared corrective result. These reads do not authorize mutations or guarantee that
moderation cannot change after the query. See [Web's constraint contract](../Koan.Web/TECHNICAL.md#normalized-read-constraints-and-counterpart-authority).

Source-bound `EmitDecision.Project(rows, mapper)` views use the same endpoint checks and per-row access
manifest. Collection and Query tools return the mapped view without a second MCP projection or policy
decision. Normalized `QueryOptions.Shape` and `IncludeRelationships` let application emit hooks choose
`Next` for framework shapes on either transport. A mapping failure returns no partial view.

## What this package composes

Discovery supplies the surface -- `[McpEntity]` entities, `[McpTool]` workflows and `[Tool]` routes -- and the caller's
identity and grants decide which of it exists for that session. A route tool is an `McpCustomTool` with a `Route`:
`RouteToolInvoker` maps a call to a request and the answer to a result, and `Koan.Web`'s `KoanWebPipeline` answers that request in process
through the host's whole pipeline as the caller (ARCH-0144), so there is no second definition to keep alike, and `McpToolStartCheck` stops the host at start over two tools of one name (ARCH-0141). With
`ReadByAddress`, `read` is an `McpCustomTool` too, marked `Reads`: `AddressReader` takes an address through `Addresses`, the one
rule of what an address of the application is, and sends its GET through the same pipeline; `RouteToolInvoker` takes an
`address` by the same rule and matches it to the route's values (AI-0042). What the caller receives back is MCP
tools and resources, JSON-RPC results, and transport health, with a structured failure rather than a
silent omission for an invalid envelope, an unavailable tool, a denied grant, or a transport fault. `ToolAnswers` is the
one mapping of an answer to a result and of a refusal to its `Problem`; `McpRpcDispatcher.CreateError` puts one in every
JSON-RPC error, and `McpInstructions` decides what `initialize` tells, from an application's `IMcpInstructions` first.

## Runtime fact resource

`RuntimeFactsResourceProvider` owns `koan://facts`. It resolves `IKoanRuntimeFacts` from the same host
and serializes `Current` with `KoanFactJson`; it does not rebuild composition or scrape logs.

The resource contains no arbitrary provider payload, raw exception text, stack trace, or configuration
value. It can expose topology identifiers, so remote MCP transports must retain their authentication
and authorization posture.

Consumers must:

1. check envelope `schema` before binding new fields;
2. treat `complete: false` as unknown;
3. branch on fact `code`, `reasonCode`, `kind`, and `state`;
4. present `summary` and `correction` as guidance, not stable protocol tokens.

## Composition

- Resource providers register through `IMcpResourceProvider` and are projected by the shared MCP RPC
  handler.
- `koan://self` introduces the application and its caller-visible Entity plus custom-workflow surface.
- `koan://entities` describes caller-visible entities and verbs.
- `koan://facts` explains host composition decisions and degraded states.

Custom-tool visibility is calculated once by `CustomToolProjection` and reused by protocol listing,
remote dispatch, Explorer projection, and `koan://self`. A null principal preserves the established
trusted local-STDIO surface; a concrete remote principal applies server authentication, required
scopes, and operational-toolset enablement. Disabled or unauthorized tools leave no trace. `McpStoragePolicy.Hides` runs first in `McpVerbVisibility.Allows`
(ahead of the STDIO null-principal shortcut) and in `EntityProjection.Visible` (`koan://entities`, `koan://self`),
hiding mutation tools for read-only Entities via `EntityStoragePolicies.For` without constructing a repository;
`EndpointToolExecutor` refuses direct calls to hidden mutation tools with `McpErrorCodes.ReadOnly` (`"read_only"`)
before payload validation or binding.

`McpCustomToolRegistry` owns custom input schemas. A tool declared with `IsMutation=true` advertises
the shared `McpDryRun.ArgumentName` control; the handler already accepts that control and returns an
honest non-executing partial rehearsal. Entity schema synthesis treats the CLR/wire property name as
the normal description fallback. Optional prose metadata improves agent guidance but its absence is
not an operational warning.

## Transports

STDIO is enabled by default. When `EnableStreamableHttpTransport` is true, Koan hosts modern Streamable
HTTP on the single `HttpRoute` (`/mcp` by default) with no session (SEC-0039): each `POST` carries one
JSON-RPC message, `initialize` included, is authorized as its own credential, and is answered as one
JSON object; a `GET` that is not a browser's and a `DELETE` answer `405`. Nothing is kept between
requests, so there is no server push, no resumption and no `listChanged`. HTTP and STDIO delegate to
the same dispatcher, authorization, and projection core. Transport choices are host-level options; every enabled edge projects the same governed capability
surface. Application-owned inputs, Entity results, and custom-tool results share
one camelCase JSON contract while protocol envelopes retain their specification-defined names.

The standard typed application serializer writes enums as member-name strings, including nested
entities, terminal summaries, relationship graphs, custom-tool results and mutation deltas. Unnamed enum values fail serialization
instead of emitting a number. The converter applies to writes (refusing unnamed numeric values) while numeric enum
input remains accepted where existing schema and admission rules permit it. It does not reinterpret numbers
inside prebuilt JSON or strings, and explicit application converters retain their own contract.
Conditional field access and stronger MCP exclusions still apply before values reach this serializer.

## References

- Runtime facts: `/docs/engineering/runtime-facts.md`
- ARCH-0111: `/docs/decisions/ARCH-0111-unified-runtime-facts.md`
- MCP conformance suite: `/tests/Suites/Mcp/Koan.Mcp.Conformance.Tests/`

## Rejected mutation deltas

MutationDeltaProjector returns no delta for a short-circuited endpoint result, even if a before-state
probe or operation label was prepared. This prevents rejected insert collisions from appearing as
committed creates. Dry-run remains prospective and uses only the existing visible before state.

## Conditional field access

MCP consumes Web's operation-bound property `[Access]` policy. It contributes the existing
`McpFieldPolicy` input/output exclusions as additional restrictions at preparation, so serialization
and caller admission cannot disagree about `[McpIgnore]`. The policy has the explicit caller,
request services, and declared input or actual typed output root. No principal-dependent decisions
live in schema caches or the tool registry.
The public infrastructure methods `RequestTranslator.Translate` and `ResponseTranslator.Translate`
return `Task<RequestTranslation>` and `Task<McpToolExecutionResult>` respectively. Direct adapter
callers await them; the registered executor handles this for normal MCP dispatch.

Request translation admits caller filters, sorts, delete predicates, and normalized patch operations
before endpoint dispatch. The common Web path walker checks nested ancestors and descendants;
`test` reads its target, `copy` reads its source and writes its destination, and `move` additionally
writes its source. Full replacements, including bulk and dry-run requests, refuse if an omitted
input-protected field could be cleared. There is no implicit merge of stored private fields.
Trusted endpoint access filters are not reclassified as caller input.
The adapter binds its effective policy once to the endpoint context. Built-in map/dict shaping
checks its actual identity and display source members after option and emit hooks, so a hook-selected
shape cannot copy an MCP-excluded member into an unannotated display string.

Entity results, typed short-circuit payloads, and custom-tool Task/ValueTask results serialize with
operation-local `System.Text.Json` contracts. Custom dispatch owns a DI scope spanning binding, invocation,
and output. A supplied typed custom argument is a whole value: it requires replacement permission
before deserialization, including for omitted or constructor-bound protected members. A policy
failure does not fall through to the lenient ungoverned argument binder or invoke the tool with a
default value. Custom imperative effects remain application-owned; typed argument admission does
not inspect what a tool later saves.

The delta projector checks effective read access before fetching a field value, serializes nested
values through the same policy, and compares the visible JSON representations. A change confined to
an unreadable descendant therefore cannot create a parent-field delta. Protocol metadata retains its
existing shape; rejected calls have no mutation delta or returned data.

Schemas remain structural. Conditional fields are a caller-neutral superset, while unconditional
MCP input exclusions remain absent from input schemas.

This protects supported typed member contracts, not arbitrary application dataflow. Copying a secret
into an unannotated view, string, or prebuilt `JsonNode` discards its field provenance. Unknown governed
runtime types and converters that bypass typed policy fail correctively; serialization is completed
before a tool payload is returned. Custom-tool side effects already executed before output failure
are not rolled back.

## Partitions and failures

A tool serves the partitions its realization serves (WEB-0087). A controller serves what its routes serve; a bare `[McpEntity]` or an
`EntityToolset` serves the entity's own rows and no partition a caller names with `set`, unless the toolset declares
`[Partitions("archive")]`. A failure nobody declared answers `It failed. Reference <id>.` and the log carries the exception under that
reference; only `StoredValueException`, whose text Koan writes for the caller, keeps its message. `/mcp/health` reports liveness only.

## Member access metadata

`McpFieldPolicy` reads a member's policy and its unstored fact from `MemberFacts.Of(member)` (SEC-0047), across the member
and every property it overrides. `[Mcp]` exposure inheritance is unchanged.
