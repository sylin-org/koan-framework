# Sylin.Koan.AI.Connector.LMStudio — technical contract

## Responsibility

This package owns LM Studio's OpenAI-compatible wire protocol and provider-specific health validation.
`Sylin.Koan.Core` owns discovery order; `Sylin.Koan.AI` compiles the provider topology and owns source routing.

The provider contributes id `lmstudio`. Its adapter is a DI-owned singleton, and its memoized per-endpoint HTTP
clients are disposed with the host. LM Studio is declared as an external service, so orchestration and inspection do
not promise a container Koan cannot responsibly provision.

## Configuration and election

- Options bind only from `Koan:Ai:LMStudio`.
- `Endpoints` lists the source's servers in the order a call tries them, or `ConnectionStrings:LMStudio` names one.
  Several servers are route children of the `ai:lmstudio` node (core's `NodeDeclaration.Routes`): the node serves while
  any child serves, and a call takes the first serving child. Both forms, or `auto` in a list, leaves the host
  starting and the node Misconfigured, with a correction.
- Explicit placement is authoritative even when automatic discovery is disabled.
- With no explicit placement, the shared Core discovery pipeline evaluates composed candidates, conventional
  container topology, Docker host gateway, local loopback, and Aspire binding.
- Health validation calls `GET /v1/models`, attaches `ApiKey` as a Bearer token, and can require `DefaultModel`.

The AI layer composes one `lmstudio` source, node `ai:lmstudio`, whose route is its one server. Chat and Embedding
remain routable even when no default model is configured; the request must then name its model.

## Protocol and readiness

- Chat posts `/v1/chat/completions`; streaming parses SSE frames through `[DONE]`.
- Embeddings post `/v1/embeddings`; model listing and readiness use `/v1/models`.
- Trailing `/v1` in an endpoint is normalized before relative protocol calls.
- Request timeout comes from `RequestTimeoutSeconds`.
- Readiness verifies endpoint reachability and the configured default model. Missing default model availability is
  degraded rather than falsely reported ready.
- The adapter is a node in the host's graph (`ai:lmstudio`): it is the node's probe, and a validate step checks the
  default model. The node is required for host readiness only when `Koan:Providers:Ai` names lmstudio. Chat, embed
  and streaming calls await the node up to `ReadyTimeout` (30 s) and otherwise fail with `NodeNotReadyException`,
  which names the reason and the correction. The node's state appears in `/health/ready` and the runtime facts.

## Boundaries

The package does not start LM Studio, load a model, manufacture an API key, guarantee OpenAI compatibility beyond
the operations implemented here, or make an unavailable automatic candidate fatal. Inference is retried only within
`Koan:Ai:Retry` (declared `RetryScope.Safe`, as every AI connector), and a failed call is an `AdapterFailureException` naming its node.
