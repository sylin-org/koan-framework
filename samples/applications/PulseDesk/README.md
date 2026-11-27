# PulseDesk — Flagship B2B Agentic Support Desk

PulseDesk is a complete multi-tenant B2B support operations desk built on Koan 1.0:

- **Canon customer intake & `[Pii]` protection** (`Domain/Models.cs`): `Customer` extends `CanonEntity` with `[MatchKey, Trim, Lowercase]` on `Email`, `OnIntake()` phone normalization, and `[Pii]` on `Phone` (AES-GCM encrypted at rest in SQLite, scrubbed from AI prompts, and redacted on MCP schemas and tool responses).
- **Multi-tenant isolation & Dev Auth** (`Initialization/PulseDeskModule.cs`): `Koan.Tenancy`, `Koan.Identity`, `Koan.Identity.Tenancy`, and `Koan.Web.Auth` isolate every tenant's tickets and customers (`acme` and `globex`) with `/auth/dev` persona sign-in.
- **Local semantic search & live SSE** (`Domain/Models.cs`, `Web/PulseDeskControllers.cs`): `Ticket` declares `[Embed("{Subject}\n{Body}", Model = "all-MiniLM-L6-v2", Dimensions = 384)]` and `[StreamChanges]`, giving `TicketsController : EntityController<Ticket>` CRUD, `ETag`/`If-Match`, `/api/tickets/search`, `/api/tickets/stream` SSE, and governed MCP tools.
- **Declared analytics** (`Ticket.Configure()`): `Analytics.Question<Ticket>(...)` projects ticket counts by status and priority over DuckDB.
- **Typed AI workloads & traced receipt** (`Domain/Workloads.cs`): `SafetyGate` (`AiJudge<Ticket>`), `OpsInvestigator` (`AiAgent` with `[Tools<Ticket, Customer>]`), `Understand<DraftReply>`, and `.Verify(against: ...)` compose inside `SupportTriage : AiPlaybook<Ticket, TriageResolution>` with step-by-step `AiReceipt` tracing.

## Run locally

Run [`start.bat`](start.bat) on Windows or:

```powershell
dotnet run --project samples/applications/PulseDesk
```

Open `http://localhost:5000` in your browser to use the **Interactive Koan Dev Ribbon** (persona/tenant switcher, live **AI Runtime Selector** powered by `/ai/sources` & `/ai/sources/select`, live SSE stream indicator, AI receipt & `/.well-known/Koan/facts` drawer, and `/mcp/explorer` link).

> **Note on chat inference:** Local embeddings (`all-MiniLM-L6-v2` via ONNX), `SqliteVec` vector search, SQLite persistence, DuckDB analytics, Canon intake, `[Pii]` encryption, SSE, and MCP work offline out of the box. Running `SupportTriage` chat/judge steps live uses any active Cloud API (`OPENAI_API_KEY`, `ANTHROPIC_API_KEY`, `GEMINI_API_KEY`), local subscription CLI (`claude`, `codex`, `gemini`), or local `Ollama` runtime discovered by `/ai/sources`. The automated suite exercises the full `SupportTriage` playbook deterministically via `AddInMemoryAi(...)`.

## Explore the surface

1. **Seed sample data** from the UI or `POST /api/ops/seed`.
2. **Canon customer intake**: `POST /api/canon/customer` with `{"email":" Alice@Acme.COM ","name":"Alice Chen","phone":"+1 (415) 555-0199","planTier":"Enterprise"}`.
3. **Semantic ticket search**: `GET /api/tickets/search?q=eu-west%20webhook%20timeout&topK=5`.
4. **Live SSE**: `curl.exe -N http://localhost:5000/api/tickets/stream`.
5. **Traced & streamed AI triage**: `POST /api/ops/tickets/{id}/triage` or `GET /api/ops/tickets/{id}/triage/stream` (`Ai.StreamTrace` SSE).
6. **Live AI runtime selector**: `GET /ai/sources` and `POST /ai/sources/select`.
7. **Composition facts & MCP**: `GET /.well-known/Koan/facts`, `/mcp/explorer`, and `POST /mcp` (`support_triage` playbook tool + `ticket_*` / `customer_*` entity tools).

---

**Working with a coding agent?** [AGENTS.md](../../../AGENTS.md) at the repository root orients any agent to Koan's application grammar, evidence files, and capability map.
