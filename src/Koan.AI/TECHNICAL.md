---
uid: reference.modules.Koan.ai
title: Koan.AI - Technical Reference
description: AI source composition and election, source routing, and semantic operations.
packages: [Sylin.Koan.AI]
source: src/Koan.AI/
---

## Ownership

`Sylin.Koan.AI` owns source composition, election, the adapter catalog, source routing, recipes, category policy,
and the `Ai` facade. Provider packages own protocol translation, exact options, a discovery adapter, and one
`AiProfile` per adapter: declared data, no activation code. Core owns the node graph, generic service discovery and
readiness.

Every provider has the same lifecycle:

1. A referenced connector module registers each adapter once with `services.AddAiProvider(...)`.
2. At startup the AI layer's compose step reads each adapter's `AiProfile`: it applies the profile's environment
   gate, checks the credential, resolves the route (a configured address, a Zen Garden intent, or discovery for
   `auto`), and checks a subscription CLI from static facts: its executable resolves and one of its own sign-in
   files is present. Compose starts no process and calls no model; a key, configured or in the environment, never
   signs a CLI in. The CLI's probe (`--version`) runs at reach.
3. It elects one source per verb (Ai§7): the source `Koan:Providers:Ai.<Verb>`, else `Koan:Providers:Ai`, names,
   else a signed-in subscription CLI, else the highest priority. Facts `ai.elected.<verb>` record the winner and
   the reason. `AiSourceComposition` is the one reader of the removed keys (`Koan:Ai:Provider`,
   `Koan:Ai:Providers:*`, `Koan:Ai:{Chat,Embed,Ocr}:Source`, `Koan:Providers:Ai:<Name>`), and reads them only to
   refuse them as `ai.configuration.refused` facts; a `Koan:Providers:Ai.<Name>` naming no verb is a rejected
   `ai.elected.<name>` fact.
4. It declares one node `ai:<id>` per source in the host's adapter graph (required when elected), attaches the
   source's `AiSourceSlot` (adapter, profile, catalog, concurrency, route), and derives the endpoint descriptor from
   the profile.
5. Routing elects a source by capability, then resolves that source's provider adapter.

Two adapters claiming one id fail composition. Adapters are DI-owned singletons; disposable provider resources have
one host lifetime.

## Sources and routing

A source is one adapter at one or more routes (`AiProfile.Routes`, in the order a call tries them). Compose declares
one route as the node's `Route` and several as its `Routes`, each a route child the node reaches in order; the node
serves while any child serves. `AiSourceSlot.Serving()` is the server a call goes to: the node itself for one route,
else the first serving child, else the first child, so the call fails with its reason. `AiTraceScope` awaits the
node's readiness and then that server's; the request carries its route, read once the call has met the node. `auto`
is allowed only alone: in a list it is the node's Misconfigured verdict. An adapter whose own route settings name the
server twice (two placements) states it in its profile (`AiProfile.Misconfigured`), and its node is Misconfigured
with that correction. A leftover `Koan:Ai:Sources:<name>`
entry is refused the same way. If it names a known provider, that provider's node is Misconfigured with a correction
naming the adapter's route setting (`AiProfile.RouteSetting`). Otherwise it is a rejected `ai.sources.refused` fact
with a boot warning. Neither stops startup, and other sources are unaffected.

The router handles capability and category intent, optional source/model hints, recipe bindings, and adapter
resolution. A capability declaration means the adapter implements that operation; it does not guarantee a
particular model is installed or healthy.

`AiRouteHints.Source` carries a source name; `WithSource` is its fluent expression. Explicit source and model
hints are orthogonal and are preserved together. The router validates
capability against the exact explicit choice and reports usable alternatives instead of falling back. Source-free
requests retain automatic election. `AdapterId` and `WithRouteAdapter` remain compatibility aliases only.

Startup provenance reports configured categories, the live adapter roster, and each source's node state, reason and
route.

Each source reports through its node: core readiness counts an elected source, and a referenced source election
did not choose shows as inactive. A node's validate step reads the source's model catalog; an authoritative catalog
that lacks the default model leaves the node degraded but serving.

## Provider failures and transient retry

`Koan.AI.Resilience` is the one owner of transient failure and failure shape for hosted HTTP providers; connectors
consume it instead of each inventing a policy.

- A connector's client is a core `AdapterHttp` (`Koan.Core.Http`) built from `AiFailure.Profile(provider,
  setupHint, retry, timeout)`, with the connector adding where its credential goes. The profile carries the host's
  `AiRetryOptions` (`AiRetryOptions.Resolve(services)`, defaulting when unregistered), the credential headers and
  query keys that never reach a capture, one `FailureMap` of vendor codes and statuses, a reader for the vendor codes
  in an error body, and `AiFailure.Create(HttpFailure, ...)` as the exception factory. Connectors declare
  every inference call `RetryScope.Safe`. The profile's `Retry` schedule counts retries after the first send, so
  `MaxAttempts` sends become `MaxAttempts - 1` retries, and `Enabled=false` is `RetrySchedule.None`.
- The OpenAI wire (`Koan.AI.Adapters.OpenAiWire`; OpenAI, GLM, LM Studio and llama.cpp) is one implementation,
  `OpenAiWireAdapterBase`, read by a provider's `OpenAiWireDialect` row: what differs in the wire between providers is
  data (routes, probe path, headers, error codes, limits, documented vector lengths), never an override. What a
  provider serves beyond chat, stream and tools is its adapter type's shape: it declares `IEmbed`, `IAiModelCatalog`
  or `INativeSchema`, and the wire's `Embed` and `ListModels` serve the interface; a type that is no `INativeSchema`
  is sent a schema as an instruction with `json_object`, and one that is no `IAiModelCatalog` (GLM) has a catalog of
  its default models that claims no authority. `OpenAiWireAdapter` is the whole shape for a local server, with its
  probe; a cloud provider derives the base and states its profile with `OpenAiWireAdapterBase.Cloud`. A local row's
  profile (`OpenAiWireAdapter.Local`) declares the node's HTTP (`OpenAiWireAdapterBase.Http`: the dialect's `FailureMap` and a
  reader of `error.code` / `error.type`) and an optional `{section}:ApiKey` credential, so compose binds the node's
  client to the elected server; a per-request server is reached with `At` over the same handler. The wire never waits
  for its node (the layer does, before every call). The node's probe is the wire's `Probe`, sent once
  (`RetryScope.Never`) and bounded by its token; a connector's discovery asks the same `OpenAiWireAdapter.Ask`.
- Retry is decided on the failure's kind. A connection failure, 408, 429, 5xx and 529 are retried, honouring
  `Retry-After` (delta-seconds or HTTP-date, then `retry-after-ms`) or a doubling backoff from
  `BaseDelayMilliseconds`, capped by `MaxDelaySeconds`, for at most `MaxAttempts` sends, with waits on the host
  `TimeProvider`. A body of at most 8 KiB is read first: a vendor code that classifies as `Forbidden` (an exhausted
  quota or balance), `Unauthenticated` or `InvalidRequest` is final whatever its status. A stream whose headers
  arrived is never resent, and a body that cannot be sent again is sent once. `Koan:Ai:Retry:Enabled=false` sends
  once. The request timeout bounds the call including waits; a call that outlives it surfaces as `Timeout`, and one
  that cannot connect as `Unreachable`.
- `AiFailure.Create(HttpFailure, provider, setupHint)` builds the exception from what `AdapterHttp` observed:
  it extracts the vendor error from the OpenAI, Anthropic, and Gemini shapes in the capture (tolerating any other),
  takes the kind, status, attempt count and `Retry-After` (or Gemini's `RetryInfo.retryDelay`), and writes the
  corrective message. `AiFailure.TryCreateFromStreamEvent` does the same for an error event inside a 200 SSE
  stream (Anthropic `event: error`, a `data:` payload whose root carries `error`).
- The vendor code and message are bounded and redacted: `AdapterHttp` removes the exact credential values the request
  carried (`Authorization`, `Proxy-Authorization`, `x-api-key`, `x-goog-api-key`, `api-key`, `OpenAI-Organization`,
  `OpenAI-Project`, each `Cookie` value, a `key=` query parameter) before the capture reaches the family, and the
  core `Redactor` removes anything key-shaped (including OpenAI `org-` and `proj_` ids); the body itself is never
  attached. The exception is core's `AdapterFailureException`: `NativeCode` is the redacted vendor code (else the
  HTTP status), `NodeId` is `AiFailure.NodeIdOf(provider)`, and the AI kinds (`AiFailureKind.Refused`, `Blocked`,
  `Truncated`, each over `InvalidRequest`, never retry-safe) ride in `Meaning.FamilyKind` through
  `AiFailure.Meaning`. There is no AI exception type. A connector logs the kind and native code, never the raw body.

## Streaming (`Koan.AI.Streaming`)

- `AiStreamReader` frames a streamed answer into `AiStreamEvent`s, over an HTTP body or any `TextReader` (a process's
  stdout): `AiStreamFraming.ServerSentEvents` (`event:` names, joined `data:` lines, comments, `[DONE]`) or
  `JsonLines`. It owns the loop, so a cancelled stream throws `OperationCanceledException`.
- `AiStreamEvent.Read<T>` reads an event's JSON; data that does not read fails the stream there as core's
  `InvalidResponse` naming the node, never skipped. Chunks already yielded stand. An adapter checks each event with
  `AiFailure.TryCreateFromStreamEvent` first, so a provider error inside a 200 fails the stream at that event.
- `AiStreamAssembler` builds the chunks: text deltas in order, tool-call deltas assembled into complete calls, usage
  read in the provider's `UsageShape` (`Cumulative` or `Incremental`) and handed out as `TokensOutInc` increments,
  and one final chunk carrying the complete `ToolCalls`, `Finish` (`ToolCalls` when calls arrived and the provider
  said nothing else), `NativeFinish`, `TokensIn` and `TokensOut`. A chunk never carries a call's deltas.
- The OpenAI-compatible base is the first user, and asks for `stream_options.include_usage` so the wire reports
  usage on a stream. The Extensions.AI bridge carries a chunk's tail beside the update, so the final chunk reaches
  `Ai.Stream` callers as the adapter built it.

`Sylin.Koan.AI.Web` maps `AdapterFailureException` to a Problem at its controller boundary.

## Prompt-only transports (`Koan.AI.Adapters`) and the CLI sub-layer (`Koan.AI.Cli`)

- `AiTranscript` renders a conversation as one prompt for a transport that takes text: `[role]` blocks, a tool result
  as `[tool:name]`, an earlier tool call as `[called tool name with {arguments}]`, then an `[attachments]` list.
  `AiTranscript.System` reads the system text apart for a transport with its own system channel.
- `AiInstructed` is the fallback for a transport without native tools or schema: the tool directive and catalog,
  the envelope's JSON Schema, one parser (`TryReadToolCalls`, reading `arguments_json` strings or `arguments`
  objects), the schema instruction, the JSON-mode instruction (`JsonMode`) and `Json`, the JSON read out of a text
  answer.
- `ICliProcessRunner.Start` starts a process and returns a `CliProcess`: stdout as a line source, then `Exit`, whose
  `CliExit` carries the code, the stderr and (on failure) the stdout, each bounded at `Redactor.CaptureLimit` and
  redacted of the environment values passed to the child before anything reads them. Cancellation, or the request's
  timeout, kills the process tree. `ScriptedCliRunner` (`Koan.AI.Testing`) replays scripted answers through the same
  `CliProcess`.
- `CliAdapterBase` (`IChat`, `IAdapterProbe`) owns the sandbox, executable resolution through the adapter's
  `CliProfile` (vendor install directories and sign-in indicators), the readiness probe and the failure shape: a
  start that fails is `Unreachable`, a timeout is `Timeout`, and a non-zero exit classifies by the adapter's
  `FailureMap` with the exit code as `NativeCode`. It declares neither `IChatStream` nor `IToolCalls`: an adapter
  that streams implements `IChatStream` itself (claude, codex, gemini; agy prints its answer whole) and answers
  `Chat` with `Whole`, the same run read to its end; tools reach a CLI through the instructed envelope. A CLI that
  writes an image as a file reads it back with `NewestImage` and `Image`.
- The CLI home is the host's (`AiCliOptions`, `Koan:Ai:Cli:Home`): a `~/` in a `CliProfile` (sign-in files, install
  directories) and codex's image cache stand for it. Unset, it is the host's `USERPROFILE` (Windows) or `HOME` setting,
  which the environment provider supplies in a standard host, else the process's profile folder. Each CLI module
  factory passes `AiCliOptions.Resolve(sp)` to its adapter, and `CliReadinessProbe` and `CliExecutableResolver` take
  the home as a parameter; nothing reads or writes the process's home variable. A child started for a home that is
  not the process's own receives it as `HOME` (and `USERPROFILE` on Windows), so the CLI reads the sign-in Koan
  checked. Specs name a temporary home with `Koan:Ai:Cli:Home`, so hosts side by side each see their own sign-in.

## Host contract

`IAiPipeline` is a composed-host singleton. When any `IAiMiddleware` is registered (`AddAiMiddleware<T>()`,
`TryAddEnumerable`, so a type registers once), the singleton is an internal `MiddlewareAiPipeline` that chains
`Prompt`, `Stream`, and `Embed` through the middlewares in registration order around `KoanAiPipeline`; otherwise it is
`KoanAiPipeline` itself. Protocol verbs that resolve adapters directly (`Rerank`, `Imagine`, `Transcribe`, `Speak`,
System-1 `Judge`) do not pass through middleware.

The compose step (`AiSourceComposition`) writes one election record per verb (`AiElection`, an `AiElected` per verb)
and records a `KoanFactKind.Election` fact `ai.elected.<verb>` for each: `Selected` with its reason, or `Rejected` with
the correction when configuration named a source that is unknown or lacks the verb. It logs one `ai.election` boot
line. A priority tie is broken by source name. The sources are the host graph's `AiSourceSlot`s; every adapter call
goes through its source's node, so a node that does not serve refuses the call with its reason.

`Ai` resolves the pipeline from the active host at operation time and does not
retain a process-global provider. Optional probes return absence; required operations distinguish missing host,
disposed host, and missing pipeline with `KoanHostContextException`.

## Extension contract

Provider authors implement narrow interfaces under `Koan.AI.Contracts.*` in `Sylin.Koan.AI`, register the adapter as a singleton in
a normal `KoanModule`, and contribute one runtime activator through `AiProviderContributionTarget`. The activator
describes what is usable in this host; it does not mutate a global registry. Endpoint-backed providers should use the
AI-owned source builder and Core discovery rather than duplicating topology, precedence, probing, or naming policy.
An OpenAI-wire server's discovery probe (`OpenAiWireAdapter.Ask` with the provider's row) asks the row's probe route
(`GET v1/models`, or llama.cpp's `GET health`) with no key, so a server that refuses the missing credential (401 or 403) is still found, as `Unauthenticated`. A
`requiredModel` discovery parameter is a filter applied after the probe (`Admits`): it lists the models with the
`apiKey` discovery parameter and accepts the server only when the model is there.

## Prompt template egress

Values rendered into an AI work template, judge, agent input or media prompt (`AiTemplateRenderer`) leave on the Agent
egress (SEC-0045). A member whose `FieldPolicy.MayLeave(Egress.Agent)` is false is omitted from both the serialized
input and the placeholder map, at every nesting depth the serializer reaches. `[AllowClassifiedAi]` on the member or its
owning type opts a privileged member back in; a write-only privileged member never leaves. The member's policy and its
opt-in are one `MemberFacts` fold (SEC-0047), read across the member and every property it overrides:
`AllowClassifiedAiAttribute` implements Data.Abstractions' `IAllowClassifiedAiAttribute` so the fold sees it without
naming this assembly.
