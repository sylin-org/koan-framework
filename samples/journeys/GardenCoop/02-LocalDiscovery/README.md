# GardenCoop 02 — Local Discovery

Chapter 2 is the complete Garden Journal plus one new business capability: describe produce in ordinary words and find the closest co-op harvest, exposed over both the built-in semantic search endpoint and governed MCP tools. The query `ripe red tomato` ranks **Heirloom Tomatoes** first while data, vectors, and embeddings stay local.

## Diff Receipt vs Chapter 01

| Change | Added / Updated | Outcome |
|---|---|---|
| Packages Added | `Koan.Data.AI`, `Koan.AI.Connector.Onnx`, `Koan.Data.Vector.Connector.SqliteVec`, `Koan.Mcp` | Local ONNX embeddings, sqlite-vec storage, built-in `search` endpoint, and MCP tool projection |
| Domain Model | `Produce` with `[Embed("{Name}. {Description}", Model = "all-MiniLM-L6-v2", Dimensions = 384)]` and `[Mcp("Seasonal garden harvest catalog", Name = "produce")]` | Saving `Produce` indexes vectors automatically and projects `produce_semantic_search` |
| Controller Surface | 1-line `ProduceController : EntityReadController<Produce>` | Zero custom search controller; serves `GET /api/garden/produce/search?q=...&topK=3` |

## Run the cumulative result

From the repository root:

```pwsh
dotnet run --project samples/journeys/GardenCoop/02-LocalDiscovery -- --urls http://localhost:5092
```

Or on Windows, run `start.bat` inside `samples/journeys/GardenCoop/02-LocalDiscovery`.

Open <http://localhost:5092>. The Dashboard and Admin tabs retain Chapter 1's watering workflow and live SSE reminders; **Local discovery** adds semantic produce search. No Docker runtime, model endpoint, vector server, API key, or manual bootstrap is required.

Useful inspection points:

- `GET /api/garden/reminders` — Chapter 1's watering result;
- `GET /api/garden/reminders/stream` — live SSE reminder change stream;
- `GET /api/garden/produce` — five conventional Produce entities;
- `GET /api/garden/produce/search?q=ripe%20red%20tomato&topK=3` — the built-in semantic search endpoint returning `EntitySemanticSearchHit<Produce>[]`;
- `POST /mcp` (`tools/list`) — governed MCP tools including `produce_semantic_search`;
- `GET /.well-known/Koan/facts` — composition and provider decisions;
- `GET /health/ready` — canonical readiness.

## The capability addition

Chapter 2 keeps the same four-line host (`await app.RunAsync();`), garden entities (`IConfiguredEntity`), 4-tier controllers, UI, and executable contract. It deletes the hand-rolled search endpoint in favor of the framework's built-in `EntityReadController<Produce>.Search` and `[Mcp]` projection.

`[Embed]` on `Produce` makes its normal `Save()` create the local vector index (384 dimensions via `all-MiniLM-L6-v2`), while `[Mcp("Seasonal garden harvest catalog", Name = "produce")]` projects `produce_semantic_search` and read tools automatically. Application code does not select providers or orchestrate their startup.

The supported deployment shape is a self-contained folder. This chapter does not claim NativeAOT, a literal single-file artifact, or untested operating-system portability.

Continue to [Chapter 3 — Multi-Co-op](../03-MultiCoop/README.md) to add tenant isolation, development personas, and `[Pii]` field encryption without losing any of this application.

---

**Working with a coding agent?** [AGENTS.md](../../../../AGENTS.md) at the repository root orients any agent to Koan's application grammar, the evidence an application produces about itself, and the capability map. If you lifted this sample out of the repository, start from the [agent retrieval map](https://github.com/sylin-org/koan-framework/blob/main/llms.txt).
