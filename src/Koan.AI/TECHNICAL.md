---
uid: reference.modules.Koan.ai
title: Koan.AI - Technical Reference
description: AI provider compilation, source routing, health, and semantic operations.
packages: [Sylin.Koan.AI]
source: src/Koan.AI/
---

## Ownership

`Sylin.Koan.AI` owns the concern-level provider plan, adapter catalog, source routing, health observation, recipes,
category policy, and the `Ai` facade. Provider packages own only protocol translation, exact options, discovery
health qualification, and a thin activation description. Core owns generic service discovery and semantic
contribution scheduling.

This separation gives every provider the same lifecycle:

1. Referenced Koan modules contribute provider id plus activator type during composition.
2. Core compiles those contributions into one deterministic `AiProviderPlan`.
3. AI activates providers once at startup and validates id agreement, DI ownership, and source/provider agreement.
4. Only after every activation succeeds does AI publish the adapter catalog and provider sources.
5. Routing elects a source by capability, then resolves that source's provider adapter.

Duplicate provider ids or activator types fail composition. Adapters must be DI-owned singletons; disposable provider
resources therefore have one host lifetime rather than an unmanaged process lifetime.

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

`AiSourcesHealthContributor` composes as one element of the standard `IHealthContributor` collection and is
noncritical by default. Its readiness data reports healthy, unhealthy, unknown, and recovering member counts.
Unknown or recovering members are not false-green: an entirely unprobed source reports `unknown`, while a source
with explicit failures and no healthy member reports `unhealthy`. Core's critical-only readiness policy can therefore
keep the overall application ready while still exposing an unavailable AI subsystem and `critical=false`.

## Provider failures and transient retry

`Koan.AI.Resilience` is the one owner of transient failure and failure shape for hosted HTTP providers; connectors
consume it instead of each inventing a policy.

- `AiHttpClientFactory.Create(IServiceProvider, TimeSpan)` builds a connector's client: `AiTransientRetryHandler` over
  a `SocketsHttpHandler` (cookies off, pooled connections recycled), with the host's `AiRetryOptions` and
  `TimeProvider`, each defaulting when unregistered.
- A 429 is not always transient. When its body is at most 8 KiB and carries a vendor code that classifies as
  `Forbidden` (an exhausted quota or balance), `Unauthenticated` or `InvalidRequest`, it is returned at once with its
  body intact and is not retried.
- `AiTransientRetryHandler` retries HTTP 429, 503, and Anthropic's 529 and nothing else: no other status, no network
  exception, never a success (a stream whose headers arrived is handed over untouched), and only while the request
  content is replayable (`ByteArrayContent`/`StringContent`, `ReadOnlyMemoryContent`, multipart of those; never
  `StreamContent`). A wait is the provider's `Retry-After` (delta-seconds or HTTP-date, then `retry-after-ms`) or a
  doubling backoff from `BaseDelayMilliseconds`, capped by `MaxDelaySeconds`; at most `MaxAttempts` sends are made.
  Waits run through the injected `TimeProvider` and the request's cancellation token, so `HttpClient.Timeout` bounds
  the exchange including waits. `Koan:Ai:Retry:Enabled=false` sends once. The effective values appear in startup
  facts.
- `AiProviderFailure.EnsureSuccess` replaces `EnsureSuccessStatusCode()`. It reads at most 8 KiB of the error body,
  extracts the vendor error from the OpenAI, Anthropic, and Gemini shapes (tolerating any other), classifies by vendor
  code first and status second, reads `Retry-After` (and Gemini's `RetryInfo.retryDelay`), and throws
  `AiProviderException`. `AiProviderFailure.TryCreateFromStreamEvent` does the same for an error event inside a 200
  SSE stream (Anthropic `event: error`, a `data:` payload whose root carries `error`).
- The vendor code and message are bounded and redacted: the exact credential values the request carried
  (`Authorization`, `Proxy-Authorization`, `x-api-key`, `x-goog-api-key`, `api-key`, `OpenAI-Organization`,
  `OpenAI-Project`, each `Cookie` value, a `key=` query parameter) and anything key-shaped (including OpenAI `org-`
  and `proj_` ids) are replaced, and the body itself is never attached. The public `AiProviderException` constructor
  applies the same pattern redaction and bound to `ProviderErrorCode` and `ProviderMessage`, so vendor text from a
  producer that skipped `AiProviderFailure` cannot carry a key-shaped value either. A connector logs the exception's
  message, never the raw body.

`Sylin.Koan.AI.Web` maps `AiProviderException` to a Problem at its controller boundary.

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
