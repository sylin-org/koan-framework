# SnapVault — a local photo studio that grows with you

SnapVault accepts a photo, durably organizes it into a daily event, serves the original and gallery recipes,
grants known durable clients scoped proofing access to one event, and scales cleanly from zero-config local storage
to multi-provider AI vision, embeddings, reranking, and artistic restyling.

## Run it

From a new Koan checkout, run [`start.bat`](start.bat) or:

```powershell
dotnet run --project samples/applications/SnapVault
```

Open `http://localhost:5086` and upload a JPEG or PNG. No container, database server, AI model, vector service,
cloud credential, schema command, or tenant identifier is required. SQLite records and local blobs are kept
under `samples/applications/SnapVault/.koan/`.

The upload returns immediately with a batch identifier. A durable Koan Job stages and processes each file,
creates or reuses its UTC-day event, stores the photo, and reports progress to the browser through Server-Sent
Events. Refreshing or restarting the application does not turn that work into an application-managed queue.

## Read the business in the code

- [`Program.cs`](Program.cs) is the standard `AddKoan().AsWebApi()` host plus the SPA fallback.
- [`PhotoAsset`](Models/PhotoAsset.cs) declares the stored photo, media source, embedding, relationships,
  `IConfiguredEntity` structural `AfterRemove` cleanup, typed `PhotoCritique` vision output, and `PhotoRestyle : AiImage<PhotoAsset>` workload.
- [`PhotoProcessingJob`](Models/PhotoProcessingJob.cs) is the durable, studio-carrying unit of ingest and reanalysis work.
- [`PhotoProcessingService`](Services/PhotoProcessingService.cs) owns upload ingest, EXIF extraction, typed `Ai.Understand<PhotoCritique>`, `PhotoRestyle` generation, and batched vector search with optional `Ai.Rerank`.
- [`AnalysisCatalog`](Services/AI/AnalysisCatalog.cs) loads the embedded [`analysis-catalog.json`](Resources/analysis-catalog.json) definitions and idempotently seeds `AnalysisStyle` rows once.
- [`PhotosController`](Controllers/PhotosController.cs) extends `EntityReadController<PhotoAsset>` (read-only CRUD; writes flow through `/upload`, `/bulk/delete`, `/favorite`, `/rate`, and `/restyle`).
- [`PhotoRecipes`](Media/PhotoRecipes.cs) names the gallery transformations served on demand.

## Zero-code multi-provider AI switching (Cloud + CLI + Local)

`SnapVault.csproj` references six Koan AI provider connectors out of the box—all non-blocking on `/health/ready`
until configured or discovered. At startup, Koan probes every Cloud API, sandboxed local subscription CLI, and local
runtime without spending tokens, and `Koan.AI.Web` (when referenced) exposes live inspection and runtime switching
via `GET /ai/sources` and `POST /ai/sources/select` (or `Ai.Sources` in code):

- **OpenAI (`openai` + `codex` CLI)** (`Koan.AI.Connector.OpenAI`) — set `OPENAI_API_KEY` (or `Koan:Ai:OpenAi:ApiKey`) for GPT vision, strict JSON Schema, embeddings, and `gpt-image-1` restyling, or sign in with local `codex` CLI (`Priority = 30`).
- **Anthropic (`anthropic` + `claude` CLI)** (`Koan.AI.Connector.Anthropic`) — set `ANTHROPIC_API_KEY` for Claude vision and structured `PhotoCritique`, or sign in with local `claude` CLI (`Priority = 30`).
- **Gemini (`gemini` + `gemini` CLI)** (`Koan.AI.Connector.Gemini`) — set `GEMINI_API_KEY` for Gemini vision, embeddings, and Nano Banana (`gemini-2.5-flash-image`) `POST /api/photos/{id}/restyle`, or sign in with local `gemini` CLI (`Priority = 30`).
- **Ollama** (`Koan.AI.Connector.Ollama`) — auto-discovered local vision, chat, and embeddings (`nomic-embed-text`).
- **ComfyUI** (`Koan.AI.Connector.ComfyUi`) — local node-graph image generation and restyling via `POST /api/photos/{id}/restyle`.
- **ONNX** (`Koan.AI.Connector.Onnx`) — set `Koan:Ai:Onnx:ModelPath` (and optional `EvaluatorModelPath`) for in-process embeddings and `Ai.Rerank` search refinement.

Each unavailable or unauthenticated endpoint reports a concrete `setupHint` (`"Run 'claude auth login'"`, `"Set GEMINI_API_KEY..."`) without failing ingest or blocking readiness: uploads always complete with storage, EXIF, and recipes, and enrichment can be run or restyled later.

## Inspect the running application

Use [`requests.http`](requests.http), or inspect these directly:

- `GET /health/ready` — whether the selected runtime composition can serve work.
- `GET /.well-known/Koan/facts` — elected providers, capabilities, guarantees, and corrections.
- `GET /api/photos/stats` — the current studio totals.
- `GET /api/analysis-styles/active` — active seeded analysis styles.
- `POST /api/photos/{id}/restyle` — editorial restyle via `PhotoRestyle : AiImage<PhotoAsset>`.
- `GET /media/{photoId}` and `GET /media/{photoId}/gallery` — the original and recipe under the current validated request context.

## Honest boundaries

The checked-in Development posture supplies a local operator identity so the complete studio can be explored
without external identity infrastructure. It is not a production authentication policy. A deployed application
must choose real authentication and tenant resolution, durable infrastructure appropriate to its availability
requirements, backup and retention policy, and any desired AI/vector providers.

The meaningful supported upload path is JPEG and PNG, at most 10 files per batch and 25 MB per file. The sample
does not claim HEIC decoding, production scale, or certification of every optional provider combination.

## Verify the contract

```powershell
dotnet test tests/Suites/Samples/Koan.Samples.SnapVault.Tests/Koan.Samples.SnapVault.Tests.csproj -c Release
```

The cumulative proof boots the real web application on SQLite, uploads a generated JPEG over HTTP, drains its
durable job, verifies the stored event and photo, serves media, and checks readiness and runtime facts. Focused
tests also cover tenant isolation, guest gallery grants, proofing, cleanup, progress, and mutation behavior.

---

**Working with a coding agent?** [AGENTS.md](../../../AGENTS.md) at the repository root orients any
agent to Koan's application grammar, the evidence an application produces about itself, and the
capability map. If you lifted this sample out of the repository, start from the
[agent retrieval map](https://github.com/sylin-org/koan-framework/blob/main/llms.txt).
