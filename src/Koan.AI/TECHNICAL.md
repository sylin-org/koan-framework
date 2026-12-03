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
   `auto`), and asks a subscription CLI whether it is installed and signed in. No model is called.
3. It elects one source per verb (Ai§7): the source configuration names, else a signed-in subscription CLI, else
   the highest priority. Facts `ai.elected.<verb>` record the winner and the reason.
4. It declares one node `ai:<id>` per source in the host's adapter graph (required when elected), attaches the
   source's `AiSourceSlot` (adapter, catalog, gate, elected verbs), and derives the source definition and endpoint
   descriptor from the profile.
5. Routing elects a source by capability, then resolves that source's provider adapter.

Two adapters claiming one id fail composition. Adapters are DI-owned singletons; disposable provider resources have
one host lifetime.

## Sources and routing

An `AiSourceDefinition` is a policy-bearing collection of endpoint members. Source priority and policy select among
eligible sources and members; adapter registration does not perform endpoint election. Explicit named sources can be
declared under `Koan:Ai:Sources`. Provider-owned default sources use deterministic provider ids and member names.

The router handles capability and category intent, optional source/model hints, recipe bindings, member health, and
adapter resolution. A capability declaration means the adapter implements that operation; it does not guarantee a
particular model is installed or healthy.

`AiRouteHints.Source` carries either a source name or a pinned `source::member`; `WithSource` is its fluent
expression. Explicit source/member and model hints are orthogonal and are preserved together. The router validates
capability against the exact explicit choice and reports usable alternatives instead of falling back. Source-free
requests retain automatic election. `AdapterId` and `WithRouteAdapter` remain compatibility aliases only.

Background health observation updates member state without rebuilding provider topology. Startup provenance reports
configured categories/sources, the live adapter roster, and source/member status.

`IAiSourceControl` coordinates runtime mutation and provider-owned endpoint inspection. `AiSourceInspection`
separates overall reachability from version, installed-model, and resident-model facet availability. Successful
empty collections therefore remain distinct from facets the provider could not inspect. Adapters own all transport
and parsing; source control never becomes a provider client.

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
- The OpenAI-compatible base (llama.cpp, LM Studio) is handed its client by
  `OpenAiCompatibleAdapterBase.CreateHttp(profile, options, retry, time)`, bound to the first configured endpoint on
  the host clock, and reaches an elected or per-request endpoint with `At` over the same handler; it holds no client
  per endpoint. Its key is `OpenAiCompatibleAdapterBase.Credential(profile, options)`, an optional `ApiKey` source
  that the client and the node's profile both read. A failed call is an `AdapterFailureException` naming its node; the node's probe is
  the adapter's own `Probe`, sent once (`RetryScope.Never`) and bounded by its token.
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
  objects), the schema instruction and `Json`, the JSON read out of a text answer.
- `ICliProcessRunner.Start` starts a process and returns a `CliProcess`: stdout as a line source, then `Exit`, whose
  `CliExit` carries the code, the stderr and (on failure) the stdout, each bounded at `Redactor.CaptureLimit` and
  redacted of the environment values passed to the child before anything reads them. Cancellation, or the request's
  timeout, kills the process tree. `ScriptedCliRunner` (`Koan.AI.Testing`) replays scripted answers through the same
  `CliProcess`.
- `CliAdapterBase` (`IChat`, `IAdapterProbe`) owns the sandbox, executable resolution through the adapter's
  `CliProfile` (vendor install directories and sign-in indicators), the readiness probe and the failure shape: a
  start that fails is `Unreachable`, a timeout is `Timeout`, and a non-zero exit classifies by the adapter's
  `FailureMap` with the exit code as `NativeCode`. It declares neither `IChatStream` nor `IToolCalls`: an adapter
  that streams implements `IChatStream` itself, and tools reach a CLI through the instructed envelope.

## Host contract

`IAiPipeline` is a composed-host singleton. When any `IAiMiddleware` is registered (`AddAiMiddleware<T>()`,
`TryAddEnumerable`, so a type registers once), the singleton is an internal `MiddlewareAiPipeline` that chains
`Prompt`, `Stream`, and `Embed` through the middlewares in registration order around `KoanAiPipeline`; otherwise it is
`KoanAiPipeline` itself. Protocol verbs that resolve adapters directly (`Rerank`, `Imagine`, `Transcribe`, `Speak`,
System-1 `Judge`) do not pass through middleware.

Startup provenance (`AiProvenancePublisher`) records `KoanFactKind.Election` facts `ai.elected.chat`,
`ai.elected.embed`, and `ai.elected.judge` (judge order: `Evaluate`, then `Rerank`, then the chat winner) and one
`ai.election` boot line. A priority tie in that report is broken by source name.

`Ai` resolves the pipeline from the active host at operation time and does not
retain a process-global provider. Optional probes return absence; required operations distinguish missing host,
disposed host, and missing pipeline with `KoanHostContextException`.

## Extension contract

Provider authors implement narrow interfaces under `Koan.AI.Contracts.*` in `Sylin.Koan.AI`, register the adapter as a singleton in
a normal `KoanModule`, and contribute one runtime activator through `AiProviderContributionTarget`. The activator
describes what is usable in this host; it does not mutate a global registry. Endpoint-backed providers should use the
AI-owned source builder and Core discovery rather than duplicating topology, precedence, probing, or naming policy.
An OpenAI-compatible server's discovery probe (`OpenAiCompatibleDiscoveryAdapterBase.Probe`) asks `GET v1/models`
with no key, so a server that refuses the missing credential (401 or 403) is still found, as `Unauthenticated`. A
`requiredModel` discovery parameter is a filter applied after the probe (`Admits`): it lists the models with the
`apiKey` discovery parameter and accepts the server only when the model is there.
