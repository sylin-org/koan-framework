# GardenCoop 04 — Market Day

Chapter 4 completes the GardenCoop journey by bringing agentic AI, generated media, and DuckDB-backed analytics to Market Day. A plain-C# `AiPlaybook` (`HarvestListingStudio`) extracts a structured `MarketListing`, verifies grounding against the produce description, renders a `ProducePoster` (`AiImage<Produce>`) saved into `Koan.Media` (`PosterAsset`), and returns a step-traced `AiReceipt`. Meanwhile, `GardenSteward` (`AiAgent`) answers member questions using governed MCP tools over `[Tools<Plot, Reading, Reminder, Produce>]`, and `Reading.Configure()` declares an `Analytics.Of<Reading>()` summary question backed by DuckDB.

## Diff Receipt vs Chapter 03

| Change | Added / Updated | Outcome |
|---|---|---|
| Packages Added | `Koan.AI`, `Koan.AI.Web`, `Koan.Media.Core`, `Koan.Media.Web`, `Koan.Storage`, `Koan.Storage.Connector.Local`, `Koan.Data.Analytics`, `Koan.Data.Analytics.Web`, `Koan.Data.Connector.DuckDb`, `Koan.AI.Connector.Ollama`, `Koan.AI.Connector.OpenAI`, `Koan.AI.Connector.Anthropic`, `Koan.AI.Connector.Gemini`, `Koan.AI.Connector.ComfyUi` | Playbooks, images, agents, local media storage, DuckDB analytics, and plug-and-play Cloud, CLI, and local AI providers |
| Domain & AI Types | `PosterAsset : MediaEntity`, `ProducePoster : AiImage<Produce>`, `CommunePoster : AiImage<CommunePosterIdea>`, `MarketListing`, `[Mcp] HarvestListingStudio : AiPlaybook<Produce, HarvestPackage>`, `GardenSteward : AiAgent`, `[Mcp] Reminder.MarkWatered(...)` | Declarative AI workflows compiled at build time, `harvest_listing_studio` & `reminder_mark_watered` MCP tools, commune & produce posters, and multi-turn `AiSession` memory |
| Analytics & Endpoints | `Reading.Configure()` (`Analytics.Question<Reading>`), `PostersController : EntityReadController<PosterAsset>`, `MarketDayController` (`POST /api/garden/market/prepare/{produceId}`, `GET .../stream`, `POST .../commune-poster`, `POST .../steward`), `GET /ai/sources`, `POST /ai/sources/select`, `ReadingsAnalyticsController` | Traced & SSE-streamed listing studio, live Cloud/CLI & ImageGen (`Ai` + `Ai.Imagine`) selector, 1-line `EntityReadController` poster gallery (`?sort=-CreatedAt`), steward multi-turn Q&A, `/media/{posterId}`, and `/api/garden/analytics/readings` |

## Optional `Koan:Providers` switchboard

To pin a default AI brain and a dedicated poster engine in `appsettings.json`:

```json
"Koan": {
  "Providers": {
    "Ai": "anthropic-cli",
    "Ai.Imagine": "gemini"
  }
}
```

`"Ai"` applies to every capability it supports (`Chat`, `Understand`, `Tools`, `Vision`) while letting `Embed` route to `onnx` and `Ai.Imagine` route to `gemini` (Nano Banana), `openai` (`gpt-image-1`), or `comfyui`.

## Run the cumulative result

From the repository root:

```pwsh
dotnet run --project samples/journeys/GardenCoop/04-MarketDay -- --urls http://localhost:5094
```

Or on Windows, run `start.bat` inside `samples/journeys/GardenCoop/04-MarketDay`.

Open <http://localhost:5094>. Switch between **Riverside Co-op** and **Hilltop Co-op**, use the **AI Runtime Selector Bar** (`GET /ai/sources`, `POST /ai/sources/select`) to inspect probed Cloud (`Anthropic`, `OpenAI`, `Gemini`), local subscription CLI (`claude`, `codex`, `gemini`), and local (`Ollama`, `ComfyUI`, `ONNX`) endpoints and switch the active chat/tool runtime live with zero restart. Then open **Market Day Studio** to stream a traced produce listing + poster (`HarvestListingStudio`) or have a multi-turn conversation with **Garden Steward** (`GardenSteward.InSession(...)`) over governed MCP tools (`reminder_mark_watered`, `harvest_listing_studio`, and entity tools).

Useful inspection points:

- `GET /ai/sources` & `POST /ai/sources/select` — live Cloud, CLI, and local AI runtime discovery and switching;
- `POST /api/garden/market/prepare/heirloom-tomatoes` — runs `HarvestListingStudio` with `AiReceipt` trace;
- `GET /api/garden/market/prepare/heirloom-tomatoes/stream` — streams live `Ai.StreamTrace` SSE events (`step.started`, `step.completed`, `completed`);
- `GET /media/{posterId}` — serves the generated `PosterAsset` stored in `Koan.Media`;
- `POST /api/garden/market/steward` — invokes `GardenSteward` with governed MCP tools and optional `sessionId` (`AiSession`);
- `POST /mcp` (`tools/list`) — lists governed entity tools alongside `reminder_mark_watered` and `harvest_listing_studio`;
- `GET /api/garden/analytics/readings/garden.reading.moisture-by-plot` — runs the declared `Reading` analytics question;
- `GET /_koan`, `GET /_koan/client.mjs`, `GET /openapi/v1.json` — Development Studio, typed ES module client, and OpenAPI spec;
- `GET /.well-known/Koan/facts` — includes `HarvestListingStudio` compiled playbook topology.

[← Previous: Chapter 3 — Multi-Co-op](../03-MultiCoop/README.md) | [GardenCoop Journey](../README.md)

---

**Working with a coding agent?** [AGENTS.md](../../../../AGENTS.md) at the repository root orients any agent to Koan's application grammar, the evidence an application produces about itself, and the capability map. If you lifted this sample out of the repository, start from the [agent retrieval map](https://github.com/sylin-org/koan-framework/blob/main/llms.txt).
