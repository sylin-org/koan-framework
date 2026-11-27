# GardenCoop 04 — Market Day

Chapter 4 completes the GardenCoop journey by bringing agentic AI, generated media, and DuckDB-backed analytics to Market Day. A plain-C# `AiPlaybook` (`HarvestListingStudio`) extracts a structured `MarketListing`, verifies grounding against the produce description, renders a `ProducePoster` (`AiImage<Produce>`) saved into `Koan.Media` (`PosterAsset`), and returns a step-traced `AiReceipt`. Meanwhile, `GardenSteward` (`AiAgent`) answers member questions using governed MCP tools over `[Tools<Plot, Reading, Reminder, Produce>]`, and `Reading.Configure()` declares an `Analytics.Of<Reading>()` summary question backed by DuckDB.

## Diff Receipt vs Chapter 03

| Change | Added / Updated | Outcome |
|---|---|---|
| Packages Added | `Koan.AI`, `Koan.AI.Web`, `Koan.Media.Core`, `Koan.Media.Web`, `Koan.Storage`, `Koan.Storage.Connector.Local`, `Koan.Data.Analytics`, `Koan.Data.Analytics.Web`, `Koan.Data.Connector.DuckDb`, `Koan.AI.Connector.Ollama`, `Koan.AI.Connector.OpenAI`, `Koan.AI.Connector.Gemini`, `Koan.AI.Connector.ComfyUi` | Playbooks, images, agents, local media storage, DuckDB analytics, and plug-and-play AI providers |
| Domain & AI Types | `PosterAsset : MediaEntity`, `ProducePoster : AiImage<Produce>`, `MarketListing`, `HarvestListingStudio : AiPlaybook<Produce, HarvestPackage>`, `GardenSteward : AiAgent` | Declarative AI workflows compiled at build time and surfaced in `/.well-known/Koan/facts` |
| Analytics & Endpoints | `Reading.Configure()` (`Analytics.Question<Reading>`), `MarketDayController` (`POST /api/garden/market/prepare/{produceId}`, `POST /api/garden/market/steward`), `ReadingsAnalyticsController` | Traced listing studio, steward agent Q&A, `/media/{posterId}`, and `/api/garden/analytics/readings` |

## Run the cumulative result

From the repository root:

```pwsh
dotnet run --project samples/journeys/GardenCoop/04-MarketDay -- --urls http://localhost:5094
```

Or on Windows, run `start.bat` inside `samples/journeys/GardenCoop/04-MarketDay`.

Open <http://localhost:5094>. Switch between **Riverside Co-op** and **Hilltop Co-op**, then open the **Market Day Studio** tab to generate a traced produce listing + poster or ask the **Garden Steward** about plots, moisture readings, reminders, and harvest produce. Configure Ollama, OpenAI, Gemini, or ComfyUI in `appsettings.json` or environment variables to back chat and image generation with your preferred model runtime.

Useful inspection points:

- `POST /api/garden/market/prepare/heirloom-tomatoes` — runs `HarvestListingStudio` with `AiReceipt` trace;
- `GET /media/{posterId}` — serves the generated `PosterAsset` stored in `Koan.Media`;
- `POST /api/garden/market/steward` — invokes `GardenSteward` with governed MCP tools;
- `GET /api/garden/analytics/readings/garden.reading.moisture-by-plot` — runs the declared `Reading` analytics question;
- `GET /.well-known/Koan/facts` — includes `HarvestListingStudio` compiled playbook topology.

---

**Working with a coding agent?** [AGENTS.md](../../../../AGENTS.md) at the repository root orients any agent to Koan's application grammar, the evidence an application produces about itself, and the capability map. If you lifted this sample out of the repository, start from the [agent retrieval map](https://github.com/sylin-org/koan-framework/blob/main/llms.txt).
