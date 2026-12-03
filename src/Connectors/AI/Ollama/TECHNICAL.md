# Sylin.Koan.AI.Connector.Ollama — technical contract

## Responsibility

This package owns Ollama protocol translation and its thin activation description. `Sylin.Koan.Core` owns endpoint
discovery order and health qualification; `Sylin.Koan.AI` owns provider-plan compilation, source construction,
routing, and registry publication.

Referencing the package contributes one provider id, `ollama`, to the host's immutable AI provider plan. The adapter
is a DI-owned singleton and is disposed with the host. Per-endpoint HTTP clients are memoized and disposed by that
singleton.

## Configuration and election

- Options bind only from `Koan:Ai:Ollama`.
- `Endpoints` lists the source's servers in the order a call tries them, or `ConnectionStrings:Ollama` names one.
  Several servers are route children of the `ai:ollama` node (core's `NodeDeclaration.Routes`): the node serves while
  any child serves, and a call takes the first serving child. Both forms, or `auto` in a list, leaves the host
  starting and the node Misconfigured, with a correction.
- Explicit endpoints win over automatic discovery and do not require discovery to be enabled.
- With no explicit placement, Core discovery evaluates the composed host plan, conventional container topology,
  Docker host gateway, local loopback, and Aspire bindings through one shared election pipeline.
- Discovery health checks `GET /api/tags`.

The AI layer composes one source named `ollama`, node `ai:ollama`, whose route is the configured or discovered
server and whose default model for Chat and Embedding is `DefaultModel`.

## Protocol behavior

- Chat and streaming use Ollama's generate API and preserve cancellation.
- Embeddings use the Ollama embedding API.
- `AiPromptOptions.Think` is sent as Ollama's top-level `think` value.
- Standard prompt controls map into Ollama's options object; `VendorOptions` are provider-specific passthrough values.
- `MaxConcurrentRequests` is the source's `MaxConcurrent`: the AI layer's gate admits that many calls at once, a stream holding its place until it ends; zero means no limit.
- Ollama's answers carry no usage the layer reads, so the profile declares `Usage = None` and receipts say so.
- The source's model catalog lists `/api/tags`. An empty listing is an empty, authoritative catalog; a listing
  that fails fails the node's catalog step, which reports the node degraded.

## Boundaries

Koan does not promise delivery through a missing runtime, model availability, model compatibility with every declared
operation, TLS termination, authentication, retries, or automatic model installation. Those concerns must be
provided by the deployment or invoked explicitly through supported model-management operations.
