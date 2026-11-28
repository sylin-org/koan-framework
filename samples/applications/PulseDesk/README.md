# PulseDesk — Flagship B2B Agentic Support Desk

PulseDesk is a complete multi-tenant B2B support operations desk built on **Koan 2.0**:

- **Canon customer intake & `[Pii]` protection** (`Domain/Models.cs`): `Customer` extends `CanonEntity` with `[MatchKey, Trim, Lowercase]` on `Email`, `OnIntake()` phone normalization, and `[Pii]` on `Phone` (AES-GCM encrypted at rest in SQLite, scrubbed from AI prompts, and redacted on MCP schemas and tool responses).
- **Multi-tenant isolation & Dev Auth** (`Initialization/PulseDeskModule.cs`): `Koan.Tenancy`, `Koan.Identity`, `Koan.Identity.Tenancy`, and `Koan.Web.Auth` isolate every tenant's tickets and customers (`acme` and `globex`) with `/auth/dev` persona sign-in.
- **Local semantic search & live SSE** (`Domain/Models.cs`, `Web/PulseDeskControllers.cs`): `Ticket` declares `[Embed("{Subject}\n{Body}")]` and `[StreamChanges]`, giving `TicketsController : EntityController<Ticket>` CRUD, `ETag`/`If-Match`, `/api/tickets/search`, `/api/tickets/stream` SSE, and governed MCP tools.
- **Declared analytics** (`Ticket.Configure()`, `TicketsAnalyticsController`): `Analytics.Question<Ticket>(...)` projects ticket counts by status and priority over DuckDB, served via `/analytics/catalog`, `/analytics/ask/{name}`, and `/api/analytics/tickets/{recipe}`.
- **Typed AI workloads & traced receipt** (`Domain/Workloads.cs`): `SafetyGate` (`AiJudge<Ticket>`), `OpsInvestigator` (`AiAgent`, `IConfiguredAi` with `[Tools<Ticket, Customer>]`), `Understand<DraftReply>`, and `.Verify(against: ...)` compose inside `SupportTriage : AiPlaybook<Ticket, TriageResolution>` with step-by-step `AiReceipt` tracing.

## Workspace & Side Rail Architecture

Open `http://localhost:5000` in your browser to explore the two-column **Support Desk Workspace + Koan Side Rail**:

- **Left Column — Support Desk Workspace**:
  - Compact tenant (`Acme Ops` / `Globex Ops`), dev persona switcher (`/auth/dev/login`), and `Seed Tenant Data` controls.
  - Semantic Ticket Search (`GET /api/tickets/search`), Ticket Queue with live `SupportTriage` execution (`GET /api/ops/tickets/{id}/triage/stream` + `POST /api/ops/tickets/{id}/triage` fallback) and inline resolution/quarantine cards, and `+ New Ticket` intake.
  - Canon Customer Intake (`POST /api/canon/customer`) and decrypted Customer Directory (`GET /api/customers`).
  - Support Volume Breakdown powered by `/analytics/catalog` and `/analytics/ask/{name}`.
- **Right Column — Sticky Two-Card Side Rail**:
  - **Configuration Card**: Live per-verb AI Switchboard (`GET /ai/sources` & `POST /ai/sources/select`) for `AI Brain (Ai)`, `Understand (Ai.Understand)`, and `Verify & Embed`, plus Active Pillar Providers parsed from `/.well-known/Koan/facts`.
  - **Backend Activity Card**: Live SSE connection status, `[Pii]` MCP redaction proof (`customer_get_by_id`) & `tools/list` inspector, live `SupportTriage` step ticker & `AiReceipt` telemetry, `/health/ready` & `/.well-known/Koan/facts` inspector, and live Backend Event Stream.

## Zero-Key CLI & Local Inference

Local embeddings (`all-MiniLM-L6-v2` via **ONNX**), `SqliteVec` vector search, SQLite persistence, DuckDB analytics, Canon intake, `[Pii]` encryption, SSE, and MCP work offline out of the box.

Running `SupportTriage` chat/judge steps live uses any active runtime discovered by `/ai/sources`, including **Zero-Key local CLIs** and local models:

- **Zero-Key CLIs**: `Claude CLI` (`anthropic-cli`), `Codex CLI` (`openai-cli`), `Gemini / Agy CLI` (`gemini-cli`)
- **Local runtimes**: `ONNX` (`onnx` local embeddings/evaluation), `Ollama` (`ollama`)
- **Cloud APIs**: `Anthropic API` (`anthropic` via `ANTHROPIC_API_KEY`), `OpenAI API` (`openai` via `OPENAI_API_KEY`), `Gemini API` (`gemini` via `GEMINI_API_KEY`)

The automated test suite exercises the full `SupportTriage` playbook deterministically via `AddInMemoryAi(...)`.

## Run locally

Run [`start.bat`](start.bat) on Windows or:

```powershell
dotnet run --project samples/applications/PulseDesk
```

## Explore the surface

1. **Seed sample data** from the UI or `POST /api/ops/seed`.
2. **Canon customer intake**: `POST /api/canon/customer` with `{"email":" Alice@Acme.COM ","name":"Alice Chen","phone":"+1 (415) 555-0199","planTier":"Enterprise"}`.
3. **Semantic ticket search**: `GET /api/tickets/search?q=eu-west%20webhook%20timeout&topK=5`.
4. **Live SSE**: `curl.exe -N http://localhost:5000/api/tickets/stream`.
5. **Traced & streamed AI triage**: `POST /api/ops/tickets/{id}/triage` or `GET /api/ops/tickets/{id}/triage/stream` (`Ai.StreamTrace` SSE).
6. **Live AI runtime selector**: `GET /ai/sources` and `POST /ai/sources/select`.
7. **Composition facts & MCP**: `GET /.well-known/Koan/facts`, `/mcp/explorer`, and `POST /mcp` (`support_triage` playbook tool + `ticket_*` / `customer_*` entity tools).
8. **Development Studio, client SDK & OpenAPI**: `GET /_koan` Development Studio, `/_koan/client.mjs` (`/client.d.ts`), and `/openapi/v1.json` (`/swagger`).

---

**Working with a coding agent?** [AGENTS.md](../../../AGENTS.md) at the repository root orients any agent to Koan's application grammar, evidence files, and capability map.
