# Sylin.Koan.AI.Web

Provider-neutral HTTP projection for Koan AI. A package reference exposes chat, streaming, embeddings, OCR, provider
inspection, model inventory, and model-management operations through the same compiled AI runtime used in-process.

## Install and use

```powershell
dotnet add package Sylin.Koan.AI.Web
dotnet add package Sylin.Koan.AI.Connector.Ollama
```

```csharp
using Koan.Core;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();

var app = builder.Build();
await app.RunAsync();
```

The referenced module registers its controllers with Koan Web during `AddKoan()`.

## HTTP surface

| Method | Route | Meaning |
|---|---|---|
| `GET` | `/ai/health` | Projection/provider availability; `Inactive` is valid when no provider is active. |
| `GET` | `/ai/adapters` | Active provider identities and their capabilities, derived from the interfaces and limits each implements. |
| `GET` | `/ai/models` | Each source's catalog (its listed models, or its default models when it has no model route), each entry with its `limits` when the provider states them, plus provider-specific failures that prevented a complete result. |
| `GET` | `/ai/capabilities` | Capabilities of each active provider, derived from its interfaces and limits. |
| `POST` | `/ai/chat` | Provider-neutral `AiChatRequest` to `AiChatResponse`. |
| `POST` | `/ai/chat/stream` | Text deltas over server-sent events. |
| `POST` | `/ai/embeddings` | Provider-neutral embedding request/response. |
| `POST` | `/ai/ocr` | Multipart image OCR through an OCR-capable provider. |
| `GET` | `/ai/sources` | Provider endpoints with state, capabilities, priority, selection, and setup hints. |
| `POST` | `/ai/sources/select` | Live source selection (globally or per capability) or reset; `404` (word `absent`) for an unregistered source, `409` (word `unready`) for a registered source that cannot be selected. |
| `POST` | `/ai/adapters/{adapterId}/models/{install|refresh|flush}` | Explicit provider model management. |

## Hosted provider failures

A hosted provider failure (core's `AdapterFailureException`, naming an AI node) on `POST /ai/chat`, `POST /ai/embeddings`, or
before the first byte of `POST /ai/chat/stream` answers one Problem shape:

| Provider failure | Status | Word |
|---|---|---|
| Credentials rejected (`Unauthenticated`) or refused (`Forbidden`) | `502` | `provider-unauthenticated` / `provider-forbidden` |
| Rate limited (`RateLimited`) | `429` with `Retry-After` | `provider-rate-limited` |
| Overloaded (`Overloaded`) | `503`, with `Retry-After` when the provider sent one | `provider-overloaded` |
| Request rejected as invalid (`InvalidRequest`) | `400` | `provider-invalid-request` |
| Anything else, including an unknown model (`NotFound`, `Upstream`) | `502` | `provider-not-found` / `provider-failed` |

A credential failure is a `502`, not a `401`: the caller did nothing wrong, the server is misconfigured. In
Development the Problem `detail` is the corrective message (which configuration key or environment variable to set)
(including the attempt count) and `errors` carries the node (`node`, for example `ai:openai`) and the native code
(`providerCode`); in every other environment `detail` is a
generic sentence and `errors` is absent. No credential, request header, or upstream body ever reaches the response.
A 429 without a provider hint answers `Retry-After` with `Koan:Ai:Retry:MaxDelaySeconds`. A failure after the stream
has opened ends the stream, because its status line is already sent. Other exceptions are not mapped.

## Guarantees and boundaries

- The projection does not select, wrap, or own providers; it uses the AI runtime's compiled registry and pipeline.
- Cancellation reaches AI operations. Model inventory returns explicit per-provider failures instead of silently
  dropping them; outside Development each failure says only that listing failed.
- Authentication is required in Production unless `Koan:AI:Web:AllowAnonymousInProduction=true`, or
  `Koan:AI:Web:RequireAuthentication` decides explicitly; `Policy` and `ModelManagementPolicy` name optional
  authorization policies. Model management, which includes `POST /ai/sources/select`, is refused when
  `EnableModelManagement=false` and in Production unless it is `true`.
- A chat request is bounded by `MaxOutputTokens` (8192), `MaxInputCharacters` (200000) and, for embeddings,
  `MaxEmbeddingInputs` (256); `0` removes a bound, and an oversized request answers `413`. A model name that starts
  with `-` answers `400`. In Production the caller's `route` and vendor option fields are ignored unless
  `Koan:AI:Web:AllowCallerRoutingInProduction=true`; elsewhere they are honored with a one-time notice. Staging and Test
  admit anonymous callers by the environment law: set `RequireAuthentication=true` for a deployment that holds live keys.
- Transient retries of HTTP 429, 503, and 529 happen inside the hosted connectors' HTTP clients under
  `Koan:Ai:Retry`, owned by `Sylin.Koan.AI`; this package adds no retry of its own.
- This package does not add per-caller quotas, a rate limiter, or CORS policy. Compose those concerns through their owning ASP.NET Core/Koan modules.
- `/ai/health` describes projection/provider availability, not an external provider reachability SLA. Framework health
  and readiness remain owned by Koan AI's health contributor.

See [TECHNICAL.md](./TECHNICAL.md) for composition and response boundaries.
