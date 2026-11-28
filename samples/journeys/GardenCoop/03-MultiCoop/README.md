# GardenCoop 03 — Multi-Co-op

Chapter 3 turns GardenCoop into a multi-tenant cooperative platform. Two distinct neighborhoods—**Riverside Co-op** (`riverside`) and **Hilltop Co-op** (`hilltop`)—share one process and one SQLite file while staying strictly isolated across plots, sensors, readings, reminders, members, produce vectors, FTS5 lexical indexes, and governed MCP tools. `[Access]` enforces authenticated co-op membership and role-based write/delete gates (`member`, `steward`, `admin`).

## Diff Receipt vs Chapter 02

| Change | Added / Updated | Outcome |
|---|---|---|
| Packages Added | `Koan.Tenancy`, `Koan.Tenancy.Web`, `Koan.Identity`, `Koan.Identity.Tenancy`, `Koan.Identity.Web`, `Koan.Web.Auth` | `[CurrentTenant]` data & vector isolation, durable memberships, `/auth/dev` persona floor, and `[Access]` gates |
| Domain Model | `[Access(...)]` gates across entities; `[Privileged]` on `Member.Phone`; `[Mcp("Co-op member directory", Name = "member")]` on `Member` | Endpoints and MCP tools enforce authenticated co-op membership, steward writes, admin-only deletes, and strip `Phone` from MCP/SSE/AI surfaces |
| Multi-Co-op Seeding & UI | `Tenant.Use("riverside")` / `Tenant.Use("hilltop")`, Persona Switcher, and Co-op Roster | Live toggling between Riverside (`riley`, `mara`, `admin`) and Hilltop (`devon`, `admin`) via `/auth/dev/login` and `X-Koan-Tenant` |

## Run the cumulative result

From the repository root:

```pwsh
dotnet run --project samples/journeys/GardenCoop/03-MultiCoop -- --urls http://localhost:5093
```

Or on Windows, run `start.bat` inside `samples/journeys/GardenCoop/03-MultiCoop`.

Open <http://localhost:5093>. Use the **Demo Member Switcher** bar at the top to toggle live between **Riverside Co-op** (`riley`, `mara`, or `admin`) and **Hilltop Co-op** (`devon` or `admin`). Notice how plots, members, watering reminders, semantic + lexical produce search, and MCP agent tool calls immediately scope to the active co-op and role.

Useful inspection points (see [requests.http](requests.http)):

- `GET /auth/dev` & `POST /auth/dev/login` — zero-config development persona sign-in;
- `GET /api/garden/plots` & `GET /api/garden/members` — tenant-scoped records for the active co-op;
- `DELETE /api/garden/plots/{id}` — gated by `[Access(..., remove: "is:admin")]` (`403` for stewards/members, `200`/`204` for admins);
- `GET /api/garden/produce/search?q=pasta%20sauce&topK=3` — tenant-isolated semantic search;
- `GET /api/garden/produce/lexical?q=beefsteak%20tomatoes&topK=3` — tenant-isolated FTS5 keyword search;
- `POST /mcp` (`tools/call` on `member_collection` / `produce_semantic_search`) — tenant isolation across MCP;
- `GET /_koan`, `GET /_koan/client.mjs`, `GET /openapi/v1.json` — Development Studio, typed ES module client, and OpenAPI spec;
- `GET /.well-known/Koan/facts` & `GET /health/ready` — `Koan.Tenancy` and identity composition decisions.

[← Previous: Chapter 2 — Local Discovery](../02-LocalDiscovery/README.md) | [GardenCoop Journey](../README.md) | [Next: Chapter 4 — Market Day →](../04-MarketDay/README.md)

---

**Working with a coding agent?** [AGENTS.md](../../../../AGENTS.md) at the repository root orients any agent to Koan's application grammar, the evidence an application produces about itself, and the capability map. If you lifted this sample out of the repository, start from the [agent retrieval map](https://github.com/sylin-org/koan-framework/blob/main/llms.txt).
