# GardenCoop 02 — Local Discovery

Chapter 2 is the complete Garden Journal plus one new business capability: describe produce in ordinary words and find the closest co-op harvest, exposed over both the built-in semantic search endpoint and governed MCP tools. The query `ripe red tomato` ranks **Heirloom Tomatoes** first while data, vectors, and embeddings stay local.

## Diff Receipt vs Chapter 01

| Change | Added / Updated | Outcome |
|---|---|---|
| Packages Added | `Koan.Data.AI`, `Koan.AI.Connector.Onnx`, `Koan.Data.Vector.Connector.SqliteVec`, `Koan.Mcp` | Local ONNX embeddings, sqlite-vec storage, built-in `search` endpoint, and MCP tool projection |
| Domain Model | `Produce` with `[Embed("{Name}. {Description}")]` + `[Searchable]` on `Name`/`Description` + `[Mcp]` | Saving `Produce` updates vector & FTS5 search indexes automatically and projects `produce_semantic_search` |
| Controller Surface | `ProduceController : EntityReadController<Produce>` + `[HttpGet("lexical")]` | Serves `GET /api/garden/produce/search?q=...&topK=3` (semantic) and `GET /api/garden/produce/lexical?q=...&topK=3` (keyword) |

## Run the cumulative result

From the repository root:

```pwsh
dotnet run --project samples/journeys/GardenCoop/02-LocalDiscovery -- --urls http://localhost:5092
```

Or on Windows, run `start.bat` inside `samples/journeys/GardenCoop/02-LocalDiscovery`.

Open <http://localhost:5092>. The Dashboard and Admin tabs retain Chapter 1's watering workflow and live SSE reminders; **Harvest Catalog** adds side-by-side semantic (`[Embed]`) and exact-word FTS5 (`[Searchable]`) produce search plus a live MCP probe (`POST /mcp`). No Docker runtime, model endpoint, vector server, API key, or manual bootstrap is required.

Useful inspection points (see [requests.http](requests.http)):

- `GET /api/garden/reminders` — Chapter 1's watering result;
- `GET /api/garden/reminders/stream` — live SSE reminder change stream;
- `GET /api/garden/produce` — five conventional Produce entities;
- `GET /api/garden/produce/search?q=pasta%20sauce&topK=3` — built-in semantic search returning `EntitySemanticSearchHit<Produce>[]`;
- `GET /api/garden/produce/lexical?q=beefsteak%20tomatoes&topK=3` — SQLite FTS5 keyword search (`Produce.Search` / `ILexicalSearchRepository`);
- `POST /mcp` (`tools/list` / `tools/call`) — governed MCP tools including `produce_semantic_search`;
- `GET /_koan`, `GET /_koan/client.mjs`, `GET /openapi/v1.json` — Development Studio, typed ES module client, and OpenAPI spec;
- `GET /.well-known/Koan/facts` — composition and provider decisions;
- `GET /health/ready` — canonical readiness.

## The capability addition

Chapter 2 keeps the same four-line host (`await app.RunAsync();`), garden entities (`IConfiguredEntity`), 4-tier controllers, UI, and executable contract. It builds on `EntityReadController<Produce>.Search` (`[Embed]` / `[Searchable]`), `Produce.Search`, and `[Mcp]` tool projection.

`[Embed]` on `Produce` makes its normal `Save()` create the local vector index (384 dimensions via `all-MiniLM-L6-v2`), `[Searchable]` keeps an FTS5 keyword index synchronized on `Name` and `Description`, and `[Mcp("Seasonal garden harvest catalog", Name = "produce")]` projects `produce_semantic_search` and read tools automatically. Application code does not select providers or orchestrate their startup.

The supported deployment shape is a self-contained folder. This chapter does not claim NativeAOT, a literal single-file artifact, or untested operating-system portability.

[← Previous: Chapter 1 — Garden Journal](../01-GardenJournal/README.md) | [GardenCoop Journey](../README.md) | [Next: Chapter 3 — Multi-Co-op →](../03-MultiCoop/README.md)

---

**Working with a coding agent?** [AGENTS.md](../../../../AGENTS.md) at the repository root orients any agent to Koan's application grammar, the evidence an application produces about itself, and the capability map. If you lifted this sample out of the repository, start from the [agent retrieval map](https://github.com/sylin-org/koan-framework/blob/main/llms.txt).
