# GardenCoop — grow one useful application

GardenCoop is Koan's capability-addition journey. It starts with a real cooperative need and grows by adding one business-visible capability at a time. It is not a sequence of disconnected feature demos.

| Chapter | Preserved result | New result | Added packages / capabilities |
|---|---|---|---|
| [01 — Garden Journal](01-GardenJournal/README.md) | — | A dry reading creates one watering reminder; recovery acknowledges it and streams changes live | `Koan.Data.Core`, `Koan.Data.Connector.Sqlite`, `Koan.Web`, `Koan.Web.Sse` (`IConfiguredEntity`, `EntityScope`, `Lifecycle.States`, `[Parent<T>]`, `[StreamChanges]`, 4-tier controllers) |
| [02 — Local Discovery](02-LocalDiscovery/README.md) | Complete garden journal + SSE | Semantic (`[Embed]`) + FTS5 keyword (`[Searchable]`) produce discovery, entirely local, plus governed MCP tools | + `Koan.Data.AI`, `Koan.AI.Connector.Onnx`, `Koan.Data.Vector.Connector.SqliteVec`, `Koan.Mcp` (`[Embed]`, `[Searchable]`, `[Mcp]`, built-in `Search`) |
| [03 — Multi-Co-op](03-MultiCoop/README.md) | Complete journal + semantic & lexical discovery + MCP | Two isolated co-ops (`riverside`, `hilltop`), dev persona switching, `[Privileged]` PII protection, and role-based `[Access]` gates across REST & MCP | + `Koan.Tenancy`, `Koan.Tenancy.Web`, `Koan.Identity`, `Koan.Identity.Tenancy`, `Koan.Identity.Web`, `Koan.Web.Auth` |
| [04 — Market Day](04-MarketDay/README.md) | Multi-co-op journal + semantic/lexical discovery + MCP | Agentic Market Day studio (`AiPlaybook`, `AiImage`, `AiAgent`), `Koan.Media` poster storage, DuckDB analytics, and AI connectors | + `Koan.AI`, `Koan.AI.Web`, `Koan.Media.Core`, `Koan.Media.Web`, `Koan.Storage`, `Koan.Storage.Connector.Local`, `Koan.Data.Analytics`, `Koan.Data.Analytics.Web`, `Koan.Data.Connector.DuckDb`, `Koan.AI.Connector.{Ollama,OpenAI,Anthropic,Gemini,ComfyUi}` |

Each chapter is independently runnable and testable. A later chapter graduates only when its cumulative contract proves every earlier business result before proving the new one. That makes capability growth visible as meaningful, small steps: references add mechanics; application code adds business intent.

Access control arrives in chapter 03. Chapters 01 and 02 declare no `[Access]` on any entity, so their entities resolve to `Koan:Web:Authorization:DefaultDecision`, which defaults to `Allow`: anyone who can reach the host can read and write them over REST, and in chapter 02 over HTTP MCP (`Koan:Mcp:EnableStreamableHttpTransport` is on, `Koan:Mcp:RequireAuthentication` is not set). Chapters 03 and 04 gate entities with `[Access]` (authenticated reads, role-based writes) and sign in through the development persona floor (`/auth/dev`), which is not a production identity. None of the chapters sets `DefaultDecision` to `Forbid`. Before exposing any chapter, follow the [security hardening checklist](../../../docs/guides/security-hardening.md).

Every chapter also references `Koan.Web.Admin` and `Koan.Web.OpenApi`, exposing in Development:

- `GET /_koan` — Unified Development Studio (live endpoint explorer, typed client preview, and runtime facts);
- `GET /_koan/client.mjs` — zero-build typed ES module client synthesized from live MVC controllers;
- `GET /openapi/v1.json` — OpenAPI 3 specification.

---

**Working with a coding agent?** [AGENTS.md](../../../AGENTS.md) at the repository root orients any agent to Koan's application grammar, the evidence an application produces about itself, and the capability map.
