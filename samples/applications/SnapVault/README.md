# SnapVault — multi-studio agentic photo vault

SnapVault accepts studio uploads, durably organizes them into daily events, serves on-demand image recipes,
grants known durable clients scoped proofing access to one event, and scales from zero-config local SQLite +
`SqliteVec` + FTS5 hybrid search to multi-provider AI vision, in-process ONNX embeddings, reranking, MCP tools,
and artistic restyling on Koan 2.0.

## Run it

From a new Koan checkout, run [`start.bat`](start.bat) or:

```powershell
dotnet run --project samples/applications/SnapVault
```

Open `http://localhost:5086` and upload a JPEG or PNG. No container, database server, external AI model server,
vector service, cloud credential, schema command, or tenant identifier is required. SQLite records, `SqliteVec`
embeddings, SQLite FTS5 lexical indexes, and local blobs live under `samples/applications/SnapVault/.koan/`, and the
bundled `all-MiniLM-L6-v2` ONNX model is copied to the output directory for immediate in-process embeddings.

## Six-file Koan 2.0 architecture

- [`Program.cs`](Program.cs) — standard `AddKoan()` host with `[assembly: KoanApp(...)]` and `app.MapFallbackToFile("index.html")`.
- [`Domain/Models.cs`](Domain/Models.cs) — `PhotoRecipes`, `Event` (`[Mcp]`), `Collection` (`[Mcp]`), `[HostScoped] AnalysisStyle`,
  `UploadStaging` (`StorageEntity`), `PhotoAsset` (`MediaEntity`, `[Embed(..., Async = true)]`, `[Lexical]`, `[Mcp]`,
  `IConfiguredEntity` `AfterRemove` cascade), `PhotoSetSession` (windowed query materialization), `GalleryGrant`,
  `ProofSelection`, and `ClientAccessClosureReceipt`.
- [`Domain/Workloads.cs`](Domain/Workloads.cs) — `PhotoCritique`, `StylePick`, `PhotoRestyle : AiImage<PhotoAsset>` (`[Mcp]`),
  `AnalysisCatalog` (embedded [`analysis-catalog.json`](Resources/analysis-catalog.json)), `AiActivityLog` (20-entry
  `AiReceipt` ring buffer), `PhotoWorkloads` (`HybridSearch` fusing `PhotoAsset.Ai.SearchScored` on `SqliteVec` +
  `PhotoAsset.Lexical.Search` on SQLite FTS5 + optional `Ai.Rerank`, `ProcessUpload` with EXIF extraction,
  `GenerateCritique`, `RegenerateCritique` with summary/fact holds, `Restyle`), and `PhotoProcessingJob` (`IKoanJob` +
  SSE batch progress projection).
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
  `Ollama`, plus cloud APIs), alongside active Data, Vector, Storage, and Media pillar pills from `/.well-known/Koan/facts`.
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

The test suite boots the real web host on SQLite + `SqliteVec`, exercises upload, durable jobs, media recipes,
tenant isolation, guest gallery grants, proofing, cleanup, SSE progress, AI critique locks, and runtime facts.

---

**Working with a coding agent?** [AGENTS.md](../../../AGENTS.md) at the repository root orients any agent to Koan's
application grammar, the evidence an application produces about itself, and the capability map.
