# SnapVault — multi-studio agentic photo vault

SnapVault accepts studio uploads, durably organizes them into daily events, serves on-demand image recipes,
grants known durable clients scoped proofing access to one event, and scales from zero-config local SQLite +
`SqliteVec` hybrid search to containerized MongoDB, multi-provider AI vision, in-process ONNX embeddings,
reranking, MCP tools, and artistic restyling on Koan 2.0—with zero C# repository changes.

## Three ways to run it

### 1. Local zero-Docker studio (`SQLite` + `SqliteVec` + host CLIs)

From a new Koan checkout, run [`start.bat`](start.bat) or:

```powershell
dotnet run --project samples/applications/SnapVault
```

Open `http://localhost:5086` and upload a JPEG or PNG. No container, database server, external AI model server,
vector service, cloud credential, schema command, or tenant identifier is required. SQLite records, `SqliteVec`
embeddings, and local blobs live under `samples/applications/SnapVault/.koan/`, and the
bundled `all-MiniLM-L6-v2` ONNX model is copied to the output directory for immediate in-process embeddings.

### 2. Hybrid MongoDB sidecar (`Docker Mongo` + host `SnapVault` + host Zero-Key CLIs)

Run [`start-mongo.bat`](start-mongo.bat) (or start `mongo` manually via Docker Compose):

```powershell
samples\applications\SnapVault\start-mongo.bat
```

This starts `mongo:8.3.18` on `localhost:5087` via [`docker/compose.yml`](docker/compose.yml) and launches `SnapVault` on
the host with `Koan__Providers__Data=mongo`. Every entity (`PhotoAsset` BSON documents, `Event`, `Collection`,
`AnalysisStyle`, `PhotoProcessingJob` ledger, `GalleryGrant`, `ProofSelection`) persists in MongoDB—flipping the Side
Rail's **Active Pillar Providers** badge to `Data: mongo`—while keeping full access to your host-authenticated
Subscription CLIs (`Claude CLI`, `Codex CLI`, `Gemini / Agy CLI`).

### 3. Full containerized stack (`Docker Mongo` + containerized `SnapVault`)

Build and run both `mongo` and the containerized `snapvault` service (`Dockerfile`) from
`samples/applications/SnapVault`:

```powershell
docker compose -f docker/compose.yml --profile app up --build
```

Stop containers when finished:

```powershell
docker compose -f docker/compose.yml --profile app down
```

## Six-file Koan 2.0 architecture

- [`Program.cs`](Program.cs) — standard `AddKoan()` host with `[assembly: KoanApp(...)]` and `app.MapFallbackToFile("index.html")`.
- [`Domain/Models.cs`](Domain/Models.cs) — `PhotoRecipes`, `Event` (`[Mcp]`), `Collection` (`[Mcp]`), `[HostScoped] AnalysisStyle`,
  `UploadStaging` (`StorageEntity`), `PhotoAsset` (`MediaEntity`, `[Embed(..., Async = true)]`, `[Searchable]`, `[Mcp]`,
  `IConfiguredEntity` `AfterRemove` cascade), `PhotoSetSession` (windowed `PhotoAsset.Where` query materialization
  with `[Ttl, ExpiresAfter("24h")]`), `GalleryGrant`, `ProofSelection`, and `ClientAccessClosureReceipt`.
- [`Domain/Workloads.cs`](Domain/Workloads.cs) — `PhotoCritique`, `StylePick`, `PhotoRestyle : AiImage<PhotoAsset>` (`[Mcp]`),
  `AnalysisCatalog` (embedded [`analysis-catalog.json`](Resources/analysis-catalog.json)), `AiActivityLog` (20-entry
  `AiReceipt` ring buffer), `PhotoWorkloads` (`HybridSearch` fusing `PhotoAsset.Ai.SearchScored` on `SqliteVec` +
  `[Searchable]` `PhotoAsset.SearchScored` / `PhotoAsset.Where(...).SearchScored(...)` + optional `Ai.Rerank`,
  `ProcessUpload` with EXIF extraction, `GenerateCritique`, `RegenerateCritique` with summary/fact holds, `Restyle`),
  and `PhotoProcessingJob` (`IKoanJob` + SSE batch progress projection).
- [`Initialization/SnapVaultModule.cs`](Initialization/SnapVaultModule.cs) — seeds default analysis styles at startup,
  registers `SnapVaultContextContributor` (`IWebContextContributor`), and enforces `[OperatorOnly]`.
- [`Web/StudioControllers.cs`](Web/StudioControllers.cs) — parameterless studio controllers (`EventsController`,
  `AnalysisStylesController`, `CollectionsController`, `UploadProgressController`, and `PhotosController`).
- [`Web/GuestAndMaintenanceControllers.cs`](Web/GuestAndMaintenanceControllers.cs) — `PhotoSetsController`,
  `GalleryController`, `ProofingController`, and `MaintenanceController`.

## Two-column Photo Vault + Koan 2.0 Side Rail

The main studio UI pairs the Photo Vault workspace with a collapsible **Koan Side Rail** (`Hide Side Rail`):

- **Configuration card**: live per-verb **AI Switchboard** powered by `Koan.AI.Web` (`GET /ai/sources`,
  `POST /ai/sources/select`, `GET /ai/health`) for `AI Brain (Ai)`, `Critique (Ai.Understand)`, `Restyle (Ai.Imagine)`,
  and passive `Embed & Rerank` providers (`Claude CLI`, `Codex CLI`, `Gemini / Agy CLI`, `ComfyUI`, `ONNX Local`,
  `Ollama`, plus cloud APIs), alongside active Data (`sqlite` or `mongo`), Vector (`sqlite-vec`), Storage, and Media
  pillar pills from `/.well-known/Koan/facts`.
- **Backend Activity card**: live `AiReceipt` telemetry from `GET /api/photos/ai-activity` (`provider`, `model`,
  `tokensIn→tokensOut`, `latency`, and step traces for `Understand<PhotoCritique>`, `PhotoRestyle`, and `HybridSearch`),
  `/health/ready` and `/.well-known/Koan/facts` inspection, and a live backend event stream.

## Zero-key multi-provider AI switching (Cloud + CLI + Local)

`SnapVault.csproj` references six Koan AI provider connectors plus `Koan.AI.Web` and `Koan.Mcp`—all non-blocking on
`/health/ready` until configured or discovered:

- **Claude CLI & Anthropic API (`anthropic-cli` / `anthropic`)** (`Koan.AI.Connector.Anthropic`)
- **Codex CLI & OpenAI API (`openai-cli` / `openai`)** (`Koan.AI.Connector.OpenAI`)
- **Gemini / Agy CLI & Gemini API (`gemini-cli` / `gemini`)** (`Koan.AI.Connector.Gemini`)
- **ComfyUI (`comfyui`)** (`Koan.AI.Connector.ComfyUi`) — local node-graph image generation and restyling
- **ONNX (`onnx`)** (`Koan.AI.Connector.Onnx`) — bundled `all-MiniLM-L6-v2` model for zero-server embeddings
- **Ollama (`ollama`)** (`Koan.AI.Connector.Ollama`) — auto-discovered local vision, chat, and embeddings

## Inspect & verify

Use [`requests.http`](requests.http) or run the test suite:

```powershell
dotnet test tests/Suites/Samples/Koan.Samples.SnapVault.Tests/Koan.Samples.SnapVault.Tests.csproj -c Release
```

The test suite boots the real web host, exercises upload, durable jobs, media recipes, tenant isolation, guest gallery
grants, proofing, cleanup, SSE progress, AI critique locks, and runtime facts.

In Development, Koan also exposes the built-in **Development Studio** (`GET /_koan`), typed ESM client
(`/_koan/client.mjs`), and OpenAPI schema (`/openapi/v1.json`).

---

**Working with a coding agent?** [AGENTS.md](../../../AGENTS.md) at the repository root orients any agent to Koan's
application grammar, the evidence an application produces about itself, and the capability map.
