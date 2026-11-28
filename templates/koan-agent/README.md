# KoanAgentApp

An agentic Koan web API: one searchable `Ticket` Entity with declarative `Lifecycle.States` (`Open` -> `Resolved`),
automatic REST + MCP projection, and a stepped `TriagePlaybook` (`AiPlaybook<Ticket, string>`) over durable SQLite.

## Run

```powershell
dotnet run
```

Use the URL ASP.NET Core prints to create, search, and resolve a ticket:

```powershell
Invoke-RestMethod -Method Post -Uri http://localhost:5000/api/tickets -ContentType application/json -Body '{"subject":"Checkout timeout","body":"504 on card confirmation"}'
Invoke-RestMethod 'http://localhost:5000/api/tickets/search?q=checkout'
```

Transition the ticket with the projected state-machine verb:

```powershell
Invoke-RestMethod -Method Post -Uri http://localhost:5000/api/tickets/<id>/resolve -ContentType application/json -Body '{"resolution":"Retry policy updated"}'
```

## Read the application

| File | Business meaning |
|---|---|
| `Ticket.cs` | the `Entity` with `[Searchable]`, `[Mcp]`, and `Ticket.Lifecycle.States(...)` (`Open` -> `Resolved`) |
| `TicketsController.cs` | exposes CRUD, `/api/tickets/search`, and `POST /api/tickets/{id}/resolve` |
| `TriagePlaybook.cs` | `AiPlaybook<Ticket, string>` with named `Step(...)` stages exposed via `[Mcp]` |
| `Program.cs` | composes all referenced Koan capabilities with `AddKoan()` |
| `KoanAgentApp.csproj` | selects the Web app bundle, SQLite, AI runtime, and MCP projection |
| `AGENTS.md` | orients any coding agent to this application |
| `.claude/settings.json` | enables Koan's coding skills for Claude Code once trusted |

`Ticket` and `TriagePlaybook` expose MCP tools automatically for connected agents. Add an AI connector package from
the capability map (for example Ollama or OpenAI) to back `TriagePlaybook` with a live model.
