# Sylin.Koan.Templates

> Koan 2.0 is the stable .NET 10 release train.

Four `dotnet new` paths to a persisted Koan Entity application. The templates choose a proved package family; the
generated application contains business code and ordinary .NET structure, not framework scaffolding.

## Install from NuGet

```powershell
dotnet new install Sylin.Koan.Templates
```

This is the canonical entry point. The generated
[product surface](../docs/reference/product-surface.md) shows the active package inventory and capability maturity.

## First result

```powershell
dotnet new koan-web -o TodoApi
cd TodoApi
dotnet run
```

Use the URL ASP.NET Core prints, then create and read a Todo:

```powershell
Invoke-RestMethod -Method Post -Uri http://localhost:5000/api/todos -ContentType application/json -Body '{"title":"buy milk"}'
Invoke-RestMethod http://localhost:5000/api/todos
```

For an agentic web API with MCP tools, declarative state transitions, and an `AiPlaybook`:

```powershell
dotnet new koan-agent -o AgentDesk
cd AgentDesk
dotnet run
```

For semantic + keyword search over Entities:

```powershell
dotnet new koan-semsearch -o SearchApi
cd SearchApi
dotnet run
```

For a console application:

```powershell
dotnet new koan-console -o TodoConsole
cd TodoConsole
dotnet run
```

## What each template states

| Short name | Explicit application intent |
|---|---|
| `koan-web` | `AddKoan()` + `[Searchable]` `Todo : Entity` + `EntityController<Todo>` over SQLite |
| `koan-semsearch` | `AddKoan()` + `[Embed]` / `[Searchable]` `Article : Entity` + `EntityController<Article>` over SQLite, SqliteVec, and Ollama |
| `koan-agent` | `AddKoan()` + `[Mcp]` `[Searchable]` `Ticket : Entity` (`Lifecycle.States`) + `TriagePlaybook` (`AiPlaybook<Ticket, string>`) over SQLite |
| `koan-console` | `StartKoan()` + `Todo : Entity` save/get/`Where(...)` query over SQLite |

Each generated project references the appropriate Koan entry bundle and the SQLite provider. SQLite is elected by
reference priority and uses `.koan/data/koan.sqlite`; there is no generated provider registration, schema script,
repository, or version prompt. `koan-semsearch` includes `appsettings.json` only for its local Ollama endpoint and
embedding model. Add configuration only when the application intends to override a derived default.

Each generated project uses the ordinary NuGet major float `2.*`. NuGet selects the latest compatible
2.x train and cannot cross into a future breaking 3.0 package. The application does not align Koan
packages itself.

## Inspectability and next steps

Startup output reports composition, selected data provider, connection intent, readiness, and corrections. A web app
also exposes the redacted `/.well-known/Koan/facts` envelope. Add a property to `Todo` or a second Entity/controller
pair and run again; the business model and API evolve together.

To choose another backend, reference its connector and provide only the endpoint or credentials it cannot derive.
Domain and controller code remain unchanged. Provider documentation owns its migration, concurrency, durability, and
deployment guarantees.

## Requirements and boundaries

- The templates target .NET 10 and require a feed containing their compiled Koan dependency ranges.
- They are minimal learning and first-application shapes, not production security or deployment templates.
- Koan can supply supported identity, authorization gates, token issuance, trust, and tenancy primitives when their
  capability packages are referenced. The application still owns its policy declarations, exposed operations,
  credentials, HTTPS/network boundary, validation, backup, and deployment decisions.
- SQLite provides durable embedded storage, not multi-node availability or a remote database service.
- The template package is ordinary content-only NuGet packaging and supports direct `dotnet pack`.
