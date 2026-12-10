# Koan Single-File Quickstart (.NET 10)

Go from zero to a persisted, validated, concurrency-safe REST API in **one file** and under 60 seconds—no `.csproj` required.

## Run it

You only need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0):

```powershell
cd samples/quickstart
dotnet run app.cs -- --urls http://localhost:5000
```

`app.run.json` beside `app.cs` is the launch profile `dotnet run` picks up; it runs the app as `Development`. Without it, .NET names an unnamed host `Production`.

SQLite is elected automatically from `#:package Sylin.Koan.Data.Connector.Sqlite@2.*` and stores data in `.koan/data/koan.sqlite`.

## Try it in 60 seconds

In another shell, create and read back a `Todo`:

```powershell
# 1. Create a Todo (returns 201 Created + ETag header)
$created = Invoke-WebRequest -Method Post -Uri http://localhost:5000/api/todos `
  -ContentType application/json -Body '{"title":"Ship single-file quickstart"}'
$etag = $created.Headers.ETag
$todo = $created.Content | ConvertFrom-Json

# 2. List all Todos
Invoke-RestMethod http://localhost:5000/api/todos

# 3. Validation works out of the box (empty title returns 400 Problem Details)
Invoke-RestMethod -Method Post -Uri http://localhost:5000/api/todos `
  -ContentType application/json -Body '{"title":""}'

# 4. Optimistic concurrency via [Version] + ETag / If-Match
Invoke-RestMethod -Method Put -Uri "http://localhost:5000/api/todos/$($todo.id)" `
  -Headers @{ 'If-Match' = $etag } `
  -ContentType application/json `
  -Body "{`"id`":`"$($todo.id)`",`"title`":`"Shipped!`",`"done`":true,`"version`":$($todo.version)}"

# 5. Inspect dependency readiness, composition facts, and the zero-build ES module client
Invoke-RestMethod http://localhost:5000/health/ready
Invoke-RestMethod http://localhost:5000/.well-known/Koan/facts
Invoke-RestMethod http://localhost:5000/_koan/client.mjs
```

A stale `If-Match` header (for example, re-sending the old `$etag` after the update) returns `412 Precondition Failed` with a structured `Problem` response. Browser and JS callers can also import the zero-build client directly from `/_koan/client.mjs` (`import { koan } from '/_koan/client.mjs'`).

## Graduate to a project

When your single file grows into multiple Entities, controllers, or tests, scaffold a full project with the same grammar:

```powershell
dotnet new install Sylin.Koan.Templates
dotnet new koan-web -o TodoApi
```

---

**Working with a coding agent?** [AGENTS.md](../../AGENTS.md) at the repository root orients any agent to Koan's application grammar, runtime evidence endpoints, and capability map.
