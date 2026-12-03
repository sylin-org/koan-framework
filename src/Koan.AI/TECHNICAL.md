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

- A connector's client is a core `AdapterHttp` (`Koan.Core.Http`) built from `AiProviderFailure.Profile(provider,
  setupHint, retry, timeout)`, with the connector adding where its credential goes. The profile carries the host's
  `AiRetryOptions` (`AiRetryOptions.Resolve(services)`, defaulting when unregistered), the credential headers and
  query keys that never reach a capture, one `FailureMap` of vendor codes and statuses, a reader for the vendor codes
  in an error body, and `AiProviderFailure.Create(HttpFailure, ...)` as the exception factory. Connectors declare
  every inference call `RetryScope.Safe`. The profile's `Retry` schedule counts retries after the first send, so
  `MaxAttempts` sends become `MaxAttempts - 1` retries, and `Enabled=false` is `RetrySchedule.None`.
- The OpenAI-compatible base (llama.cpp, LM Studio) is handed its client by
  `OpenAiCompatibleAdapterBase.CreateHttp(profile, options, retry, time)`, bound to the first configured endpoint on
  the host clock, and reaches an elected or per-request endpoint with `At` over the same handler; it holds no client
  per endpoint. Its key is `OpenAiCompatibleAdapterBase.Credential(profile, options)`, an optional `ApiKey` source
  that the client and the node's profile both read. A failed call is an `AiProviderException`; the node's probe is
  the adapter's own `Probe`, sent once (`RetryScope.Never`) and bounded by its token.
- Retry is decided on the failure's kind. A connection failure, 408, 429, 5xx and 529 are retried, honouring
  `Retry-After` (delta-seconds or HTTP-date, then `retry-after-ms`) or a doubling backoff from
  `BaseDelayMilliseconds`, capped by `MaxDelaySeconds`, for at most `MaxAttempts` sends, with waits on the host
  `TimeProvider`. A body of at most 8 KiB is read first: a vendor code that classifies as `Forbidden` (an exhausted
  quota or balance), `Unauthenticated` or `InvalidRequest` is final whatever its status. A stream whose headers
  arrived is never resent, and a body that cannot be sent again is sent once. `Koan:Ai:Retry:Enabled=false` sends
  once. The request timeout bounds the call including waits; a call that outlives it surfaces as `Timeout`, and one
  that cannot connect as `Unreachable`.
- `AiProviderFailure.Create(HttpFailure, provider, setupHint)` builds the exception from what `AdapterHttp` observed:
  it extracts the vendor error from the OpenAI, Anthropic, and Gemini shapes in the capture (tolerating any other),
  takes the kind, status, attempt count and `Retry-After` (or Gemini's `RetryInfo.retryDelay`), and writes the
  corrective message. `AiProviderFailure.TryCreateFromStreamEvent` does the same for an error event inside a 200 SSE
  stream (Anthropic `event: error`, a `data:` payload whose root carries `error`).
- The vendor code and message are bounded and redacted: `AdapterHttp` removes the exact credential values the request
  carried (`Authorization`, `Proxy-Authorization`, `x-api-key`, `x-goog-api-key`, `api-key`, `OpenAI-Organization`,
  `OpenAI-Project`, each `Cookie` value, a `key=` query parameter) before the capture reaches the family, and the
  core `Redactor` removes anything key-shaped (including OpenAI `org-` and `proj_` ids); the body itself is never
  attached. The public `AiProviderException` constructor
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
An OpenAI-compatible server's discovery probe (`OpenAiCompatibleDiscoveryAdapterBase.Probe`) asks `GET v1/models`
with no key, so a server that refuses the missing credential (401 or 403) is still found, as `Unauthenticated`. A
`requiredModel` discovery parameter is a filter applied after the probe (`Admits`): it lists the models with the
`apiKey` discovery parameter and accepts the server only when the model is there.
