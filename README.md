# Checkme.API

Shared-checklist API, v2 (rebuild in progress). Plan: [docs/PLAN.md](docs/PLAN.md). Contract: [docs/api-v2.md](docs/api-v2.md). Work queue: [docs/BACKLOG.md](docs/BACKLOG.md).

Requires the .NET 10 SDK. Persistence is a single SQLite file.

## Layout

| Project | Role |
| --- | --- |
| `Checkme.API` | ASP.NET Core minimal hosting: endpoints, problem details, OpenAPI, `/health` |
| `Checkme.BL`, `Checkme.BL.Abstract` | Domain logic and its types (pure code, no I/O) |
| `Checkme.DAL.Abstract` | Persistence interfaces (`IListRepository`) |
| `Checkme.DAL.Sqlite` | EF Core + SQLite implementation: tables `lists`, `items`, `changes`, `applied_ops`; migrations in `Migrations/` |
| `Checkme.BL.Tests`, `Checkme.DAL.Sqlite.Tests`, `Checkme.API.Tests` | xUnit tests (domain; repository on a temp SQLite file; in-memory API host) |

## Run

```bash
dotnet run --project Checkme.API
```

Listens on http://localhost:5080 (see `Checkme.API/Properties/launchSettings.json`).
The database location comes from `ConnectionStrings:Checkme` (default `Data Source=checkme.db`, relative to the working directory); override it with the environment variable `ConnectionStrings__Checkme`.
Pending migrations are applied at startup.

Protection (api-v2.md rule 10): browser origins allowed by CORS come from `Cors:AllowedOrigins` (none by default, so cross-origin calls are refused; Development allows `http(s)://localhost:5173`; e.g. `Cors__AllowedOrigins__0=https://app.example`). Each client IP may make `RateLimiting:PermitLimit` requests (default 300) per `RateLimiting:Window` (default `00:01:00`), then gets `429` with `Retry-After`; `/health` is not limited. Request bodies over 256 KB get `413`; a list holds at most 2,000 live items (a further `add` is `rejected` with reason `list_full`).

Change log (api-v2.md rule 9): each list keeps its last `ChangeLog:MaxChangesPerList` changes (default 1,000; keep it at 1,000 or more in production); older ones are deleted when a write adds new ones. `GET .../changes?since=N` with `N` older than the oldest kept change gets `410`, and the client reloads the list.

- `POST /api/v2/lists`, `GET /api/v2/lists/{listId}`, `POST /api/v2/lists/{listId}/ops`, `GET /api/v2/lists/{listId}/changes?since=N` - see [docs/api-v2.md](docs/api-v2.md). Errors are RFC 7807 problem documents; malformed input is `400` with an `errors` map.
- `GET /health` - `200` when the database is reachable, `503` otherwise.
- `GET /openapi/v2.json` - OpenAPI document, committed as `docs/openapi-v2.json` (a test fails when they differ; regenerate with `CHECKME_UPDATE_OPENAPI=1 dotnet test --filter OpenApiDocumentTests`).

## Schema changes

Change the model in `Checkme.DAL.Sqlite/CheckmeDbContext.cs`, then add a migration (the `dotnet-ef` tool is pinned in `dotnet-tools.json`):

```bash
dotnet tool restore
dotnet dotnet-ef migrations add <Name> --project Checkme.DAL.Sqlite --output-dir Migrations
```

## Test

```bash
./scripts/check.sh
```

Restores, builds (Release) and runs every test project; exits non-zero on any failure. CI runs the same script.
