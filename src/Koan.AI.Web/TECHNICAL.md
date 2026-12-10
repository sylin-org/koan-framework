# Sylin.Koan.AI.Web — technical contract

## Composition ownership

`AiWebModule` is the single activation owner. During `AddKoan()` it registers the assembly containing `AiController`
with MVC through Koan Web's standard application-part seam. It registers no provider registry, AI pipeline, health
subscriber, middleware, or duplicate routing policy. It registers two controller filters, both applied to
`AiController` with `TypeFilter`: `AiWebAuthorizationFilter` (authentication, policies, model-management gating) and
`AiFailureFilter` (hosted-provider failure mapping).

The package depends explicitly on `Sylin.Koan.AI`, `Sylin.Koan.Web`, and
`Sylin.Koan.Web.Sse`. A package reference therefore declares projection availability while provider references declare
which native operations can execute.

## Execution

Controller actions use `IAiPipeline` for chat, streaming, and embeddings; semantic `Client` behavior for OCR; and the
host graph's AI source slots for inspection and explicit model-management requests. SSE emits non-empty text deltas
and honors request cancellation. `POST /ai/chat/stream` returns `AiPrimedStreamResult`, which reads the first delta
before the response starts and then hands the same enumerator to `Sse.Stream`, so the stream opens only once the
provider has answered. Model inventory captures a bounded adapter id/message for each provider that failed while
listing models so partial results are inspectable.

## Failure and security boundaries

ASP.NET Core model binding owns malformed-request responses. Missing providers or capabilities fail through the AI
runtime. `GET /ai/sources` projects each composed source slot with its node's state, reason, message and correction (a route
carries its state, never its URL), and the
verbs the election record names it for. `POST /ai/sources/select` carries the model-management marker and replaces election records through `Ai.Sources`: a
trimmed source id the host did not compose answers `404` with the `absent` word every Koan `404` carries; a source
whose node does not serve, or that lacks the requested verb, answers `409` with the word `unready`. Reset returns every
verb to the source startup elected. `AiFailureProblem` is the one mapping from `AdapterFailureException` (built by the hosted connectors through
`Koan.AI.Resilience.AiFailure`) to a Problem: `Unauthenticated` and `Forbidden` become `502` because the
server, not the caller, is misconfigured; `RateLimited` becomes `429` with `Retry-After` (the provider's hint, else
`Koan:Ai:Retry:MaxDelaySeconds`); `Overloaded` becomes `503` with `Retry-After` when known; `InvalidRequest` becomes
`400`; anything else `502`. `AiFailureFilter` applies it to action exceptions (`/ai/chat`, `/ai/embeddings`)
and `AiPrimedStreamResult` to a failure before the first streamed byte; exception filters do not observe result
execution, which is why the stream primes its first delta. The corrective detail (with the attempt count), the node id and
the native code are written only where `KoanEnv.Gate.DevelopmentOnly` allows. The exception itself never carries a
credential or the upstream body, so neither can reach a response or the warning the filter logs. A failure after the
stream has opened ends the response. Other exceptions are not mapped.

Transient retry is not this package's concern: the connectors' HTTP clients retry HTTP 429, 503, and 529 under
`Koan:Ai:Retry` before a failure ever reaches the controller. `AiCallerBoundary` is the one admission point for chat and embeddings bodies (token, size and input-count caps,
switch-like model names, and the caller's source and vendor options in Production). The package adds no CORS policy,
buffering threshold, or rate limiter. Applications must compose those concerns
explicitly when exposing the routes beyond a trusted boundary.
