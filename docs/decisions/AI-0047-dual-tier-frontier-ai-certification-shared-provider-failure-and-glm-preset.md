---
id: AI-0047
slug: dual-tier-frontier-ai-certification-shared-provider-failure-and-glm-preset
type: ARCHITECTURE
domain: ai
audience: [developers, architects, ai-agents]
status: current
date: 2026-11-28
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: reviewed
  scope: Koan.AI provider failure and retry owner, Koan.AI.Web failure mapping, hermetic wire-protocol suites for OpenAI, GLM, Anthropic and Gemini, and the opt-in live harness
title: Certify hosted AI providers in two tiers, give transient failure and failure shape one owner, and add GLM as an OpenAI-dialect provider
related:
  - AI-0039
  - AI-0041
  - AI-0042
  - AI-0044
  - ARCH-0120
  - ARCH-0127
  - ARCH-0128
---

# AI-0047: Certify hosted AI providers in two tiers, give transient failure and failure shape one owner, and add GLM as an OpenAI-dialect provider

## Context

The hosted providers (`OpenAI`, `Anthropic`, `Gemini`) and the HTTP projection (`Koan.AI.Web`) sat at
`demonstrated` while the local providers were `supported-extension`. Reading the code before designing the
suites found that the gap was not only evidence:

1. **No transient-failure handling existed.** Every adapter called `EnsureSuccessStatusCode()`. A `429` with
   `Retry-After`, the ordinary condition on any metered API, reached the caller as a bare
   `HttpRequestException`. The package READMEs and the AI reference said so in as many words.
2. **A failure had no shape.** An invalid key, an exhausted quota, and an overloaded upstream were the same
   exception with different status codes. Nothing named the configuration key to fix, and the upstream
   error body was written to the log at Warning.
3. **A failure inside a successful stream was invisible.** Anthropic reports `overloaded_error` as an SSE
   `error` event after a `200`. The stream reader ignored the event and the stream simply ended.
4. **The HTTP projection passed provider failures to the host's generic handler.** `/ai/chat` and
   `/ai/embeddings` had no end-to-end proof at all.
5. **The evidence was in-memory.** Connector specs used an `HttpMessageHandler` stub. That proves payload
   construction. It cannot see SSE framing, header casing, a retried request arriving twice, or what a
   real socket does when a stream is abandoned.
6. **An OpenAI-compatible provider with a different URL shape could not be reached.** The OpenAI adapter
   appends `v1/chat/completions` to its base. GLM serves `/api/paas/v4/chat/completions`.

The Epic's wording did not match the tree in several places, and the tree wins: the routes are
`/ai/embeddings` and `/ai/chat/stream`; structured output is `Ai.Chat<T>`; source targeting is
`ChatOptions.Source`, `Ai.Scope`, or `Koan:Providers:Ai`; Gemini embeds through `batchEmbedContents` and
sends `responseJsonSchema`; Anthropic has no embeddings.

**The business sentence:** reference a hosted provider, set its key, and call the model; when the provider
throttles, Koan waits as long as the provider asked and tries again, and when it cannot succeed the failure
says which key or quota to fix.

```csharp
using Koan.AI;

var summary = await Ai.Chat("Summarize this ticket in one line: ...");
var routed = await Ai.Chat("Translate to Portuguese: ...", new ChatOptions { Source = "glm" });
```

The complete action surface is a package reference and one API key, by configuration or the provider's own
environment variable. Nothing is added to `Program.cs`.

## Decision

1. **Transient failure has one owner, in `Koan.AI`.** A delegating handler retries `429`, `503`, and
   Anthropic's `529`, and nothing else. It honors `Retry-After` in both forms, bounded by a maximum delay
   and a maximum attempt count (`Koan:Ai:Retry`). It retries only while the request body can be replayed and
   only before a successful response's headers are returned, so a stream that has started is never
   retried. Delays go through `TimeProvider`. The hosted connectors build their `HttpClient` through one
   factory, so the policy cannot differ between them.
2. **A provider failure has one shape.** `AiProviderException` derives from `HttpRequestException`, so code
   that already catches the base type and reads `StatusCode` keeps working. It carries the provider, a
   `Kind` (`Unauthenticated`, `Forbidden`, `RateLimited`, `Overloaded`, `InvalidRequest`, `NotFound`,
   `Upstream`), the provider's `Retry-After` when present, and a corrective message that names the
   configuration key or environment variable. The three vendors' error bodies are read for their error code
   and classified by status and code together. The message never contains a credential, and the upstream
   body is no longer logged.
3. **An error event inside a `200` stream is a failure.** It is mapped to the same exception.
4. **`Koan.AI.Web` translates at the controller boundary.** An upstream authentication failure is `502`: the
   caller did nothing wrong, the server is misconfigured. `RateLimited` is `429` with `Retry-After`,
   `Overloaded` is `503`, `InvalidRequest` is `400`, anything else `502`. The corrective detail is shown
   only where `KoanEnv.Gate.DevelopmentOnly` allows it. No credential and no upstream body reaches a
   response.
5. **GLM is a provider id inside the OpenAI connector, not a package.** The OpenAI adapter's paths become an
   internal wire dialect. `glm` has its own options (`Koan:Ai:Glm`), activator, adapter type and endpoint
   descriptor, takes its key from configuration, `GLM_API_KEY`, or `ZHIPU_API_KEY`, defaults to the
   `open.bigmodel.cn` endpoint with the international one settable through `BaseUrl`, and stays inactive
   without a key. It declares only capabilities the vendor documents and a wire cell proves.
6. **Certification has two tiers, and only the first one gates.**
   - **Hermetic wire-protocol suites** run on every ratchet with no network and no keys. Each connector has
     its own project under `tests/Suites/AI/Connectors/` and speaks real HTTP to a loopback Kestrel server
     that journals every exchange, so a spec asserts what crossed the wire: path, headers, body fields,
     that a retried request arrived twice, that a tool result carried the matching call id. Facade cells
     run through a real `AddKoan()` host.
   - **Live verification** is opt-in twice. A live cell skips unless `KOAN_AI_LIVE=1` and its provider key
     are both present, so a developer whose shell holds a real key does not spend money by running the
     ratchet. `scripts/verify-ai-live.ps1` sets the flag, runs the ready providers one at a time with
     bounded prompts, and prints a receipt of provider, model, latency, and tokens. With
     `-RecordSanitizedFixtures` it routes traffic through a recording proxy that strips credential
     headers, organization identifiers, and addresses before anything is written, and then scans what it
     wrote.
7. **Streaming stays text-only.** Streamed tool-call deltas are not surfaced by any hosted adapter. The
   tool-calling loop is proven non-streaming through the real agent runner, and the boundary is stated in
   the reference.

## What the live tier found on 2026-11-28

The first live run is recorded here because each finding changed something, and because a live result is a
dated receipt.

- **Anthropic's default model was two days from retirement.** `claude-sonnet-4-5` retires on 2026-11-30. The
  default is now `claude-sonnet-4-6`, on which chat and streaming passed live. Newer Anthropic models reject
  the forced `tool_choice` that Koan's structured output uses; moving structured output to the vendor's
  native output format is open work, and the connector README names the models affected.
- **GLM chat passed on `glm-5.1`; GLM embeddings could not be verified.** The account used lists thirteen
  chat models and no embedding model on either endpoint, and `embedding-3` answers `1211`. The `glm`
  provider still declares embeddings, on the vendor's documentation and a hermetic cell. That declaration
  has no live receipt.
- **OpenAI could not be verified live.** The account had no credit. The hermetic suite is the only OpenAI
  evidence in this record.
- **Gemini chat and embeddings passed.**
- **An account-side refusal is reported as blocked.** The harness first reported an exhausted balance and an
  unavailable model as Koan failures. A live cell now prints a `blocked` receipt and skips, so the table
  distinguishes "Koan is wrong" from "this account cannot run this", and neither is counted as a pass.
- **A recorded run leaked nothing.** Twenty-two fixtures were written and scanned for the exact key values
  and for credential header names.

## Guarantee and correction

- A throttled or briefly unavailable provider is retried within stated bounds before the caller sees a
  failure, and a request whose body cannot be replayed is never sent twice.
- A failure names its provider, its kind, and the key or quota to fix, and carries no credential.
- Over HTTP, a provider failure is a Problem with a status that says whose fault it was.
- A live cell cannot run by accident, and a recorded fixture cannot carry a credential header.

## Consequences

- **Positive:** One retry policy and one failure shape across every hosted provider, with a hermetic proof
  per provider that the ratchet runs.
- **Positive:** GLM, and any later OpenAI-dialect provider with a different path layout, costs a dialect and
  an options type instead of a copied adapter.
- **Negative:** A caller that relied on an immediate `429` now waits up to the configured bound first. Set
  `Koan:Ai:Retry:Enabled` to `false` to restore the previous behavior.
- **Negative:** The upstream error body is no longer in the log. The provider's error code is.
- **Boundary:** The hermetic tier proves Koan's side of each wire against a server Koan wrote. It is a
  contract oracle, not the vendor. Only the live tier observes a vendor, it runs when a maintainer runs it,
  and its result is a dated receipt, not a standing guarantee (see `docs/MEMORY.md` on proofs nothing
  re-runs).
- **Boundary:** A retry after response headers, a retry of a streamed request body, and streamed tool-call
  deltas are not provided.

## Coalescence

- **Closest pattern:** `LlamaServerWireFixture` for a loopback wire server; `AiWebAuthorizationFilter` for a
  controller-boundary decision; `OpenAiCompatibleAdapterBase` for a shared OpenAI-style wire.
- **Disposition:** `absorb`. Three copies of `EnsureSuccessStatusCode()` plus a Warning log become one
  helper. No per-connector retry loop is introduced.
- **Owners:** `Koan.AI` owns transient policy and failure shape. Each connector owns its vendor's error
  vocabulary and wire. `Koan.AI.Web` owns the HTTP translation. Applications own nothing new.
- **Why not wider:** Core's HTTP stack does not know what a model provider's quota is.
- **Why not narrower:** a per-connector policy is exactly the same complexity distributed across consumers.
- **Why GLM is not on the shared OpenAI-wire base:** that base serves local servers. It has no key
  environment variable, default endpoint, or endpoint descriptor, and the hosted OpenAI adapter already
  carries the vision, document, and structured-output mapping a hosted provider needs.

## Ergonomics

No new concept is required to call a model. `AiProviderException.Kind` is discovered where a caller already
is, in a `catch`. `Koan:Ai:Retry` is three keys with working defaults. GLM reads exactly like the other
hosted providers: one key, one source name.
