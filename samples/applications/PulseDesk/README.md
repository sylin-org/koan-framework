# PulseDesk — Flagship B2B Agentic Support Desk

PulseDesk is a complete multi-tenant B2B support operations desk built on Koan 1.0:

- **Canon customer intake & `[Pii]` protection** (`Domain/Models.cs`): `Customer` extends `CanonEntity` with `[MatchKey, Trim, Lowercase]` on `Email`, `OnIntake()` phone normalization, and `[Pii]` on `Phone` (AES-GCM encrypted at rest in SQLite, scrubbed from AI prompts, and redacted on MCP schemas and tool responses).
- **Multi-tenant isolation & Dev Auth** (`Initialization/PulseDeskModule.cs`): `Koan.Tenancy`, `Koan.Identity`, `Koan.Identity.Tenancy`, and `Koan.Web.Auth` isolate every tenant's tickets and customers (`acme` and `globex`) with `/auth/dev` persona sign-in.
- **Local semantic search & live SSE** (`Domain/Models.cs`, `Web/PulseDeskControllers.cs`): `Ticket` declares `[Embed("{Subject}\n{Body}", Model = "all-MiniLM-L6-v2", Dimensions = 384)]` and `[StreamChanges]`, giving `TicketsController : EntityController<Ticket>` CRUD, `ETag`/`If-Match`, `/api/tickets/search`, `/api/tickets/stream` SSE, and governed MCP tools.
- **Declared analytics** (`Ticket.Configure()`): `Analytics.Question<Ticket>(...)` projects ticket counts by status and priority over DuckDB.
- **Typed AI workloads & traced receipt** (`Domain/Workloads.cs`): `SafetyGate` (`AiJudge<Ticket>`), `OpsInvestigator` (`AiAgent` with `[Tools<Ticket, Customer>]`), `Understand<DraftReply>`, and `.Verify(against: ...)` compose inside `SupportTriage : AiPlaybook<Ticket, TriageResolution>` with step-by-step `AiReceipt` tracing.

## Run locally

```powershell
dotnet run --project samples/applications/PulseDesk
```

Open `http://localhost:5000` in your browser to use the **Interactive Koan Dev Ribbon** (persona/tenant switcher, live SSE stream indicator, AI receipt & `/.well-known/Koan/facts` drawer, and `/mcp/explorer` link).

> **Note on chat inference:** Local embeddings (`all-MiniLM-L6-v2` via ONNX), `SqliteVec` vector search, SQLite persistence, DuckDB analytics, Canon intake, `[Pii]` encryption, SSE, and MCP work offline out of the box. Running `SupportTriage` chat/judge steps live requires an active chat provider (for example Ollama running locally, or configuring OpenAI, Anthropic, or Gemini in `appsettings.json` / user secrets). The automated suite exercises the full `SupportTriage` playbook deterministically via `AddInMemoryAi(...)`.

## Explore the surface

1. **Seed sample data** from the UI or `POST /api/ops/seed`.
2. **Canon customer intake**: `POST /api/canon/customer` with `{"email":" Alice@Acme.COM ","name":"Alice Chen","phone":"+1 (415) 555-0199","planTier":"Enterprise"}`.
3. **Semantic ticket search**: `GET /api/tickets/search?q=eu-west%20webhook%20timeout&topK=5`.
4. **Live SSE**: `curl.exe -N http://localhost:5000/api/tickets/stream`.
5. **Traced AI triage**: `POST /api/ops/tickets/{id}/triage`.
6. **Composition facts & MCP**: `GET /.well-known/Koan/facts` and `/mcp/explorer`.

---

**Working with a coding agent?** [AGENTS.md](../../../AGENTS.md) at the repository root orients any agent to Koan's application grammar, evidence files, and capability map.
