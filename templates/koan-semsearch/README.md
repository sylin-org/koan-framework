# KoanSemSearchApp

Semantic search over your own Entities: `[Embed]` makes every save produce a vector, `[Searchable]` enables
progressive keyword and hybrid ranking, SqliteVec stores vectors durably, and `EntityController<Article>`
automatically projects `GET /api/articles/search?q=...` — no hand-rolled search controller required.

## Prerequisite

A local Ollama with an embedding model (the app is configured for `nomic-embed-text`):

```powershell
ollama pull nomic-embed-text
```

## Run

```powershell
dotnet run
```

Save two articles about different subjects:

```powershell
Invoke-RestMethod -Method Post -Uri http://localhost:5000/api/articles -ContentType application/json -Body '{"title":"Sourdough starter feeding schedule","body":"Keep your sourdough starter alive with daily feedings of equal parts flour and water."}'
Invoke-RestMethod -Method Post -Uri http://localhost:5000/api/articles -ContentType application/json -Body '{"title":"Changing a flat tire on the highway","body":"Pull onto the shoulder, engage hazard lights, loosen lugs before jacking, torque in a star pattern."}'
```

Search by meaning — no keyword in common:

```powershell
Invoke-RestMethod 'http://localhost:5000/api/articles/search?q=how%20to%20replace%20a%20punctured%20tire&topK=2'
Invoke-RestMethod 'http://localhost:5000/api/articles/search?q=feeding%20my%20bread%20starter&topK=2'
```

Each query ranks its subject first. If you also reference `Sylin.Koan.Mcp` and add `[McpEntity]`,
the same declaration automatically exposes an `article_semantic_search` MCP tool for agents.

## Read the application

| File | Business meaning |
|---|---|
| `Article.cs` | the state the application owns; `[Required]` validates input and `[Embed]` + `[Searchable]` power hybrid semantic and text search |
| `ArticlesController.cs` | ordinary Entity CRUD plus auto-projected `GET /api/articles/search?q=...` — saves trigger embedding automatically |
| `appsettings.json` | which Ollama endpoint and which embedding model to use |
| `Program.cs` | compose referenced Koan capabilities |
| `KoanSemSearchApp.csproj` | the references that make all of the above available |

Change the embedding model and you must re-index: stored and query vectors only compare when the
same model produced them. See [search by meaning](https://github.com/sylin-org/koan-framework/blob/main/docs/capabilities/ai/semantic-search.md)
for the full contract.
