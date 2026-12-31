# Checkme.API

Shared-checklist API, v2 (rebuild in progress). Plan: [docs/PLAN.md](docs/PLAN.md). Contract: [docs/api-v2.md](docs/api-v2.md), stores in [docs/stores-v2.md](docs/stores-v2.md). Work queue: [docs/BACKLOG.md](docs/BACKLOG.md).

Requires the .NET 10 SDK. Persistence is a single SQLite file.

## Layout

| Project | Role |
| --- | --- |
| `Checkme.API` | ASP.NET Core minimal hosting: endpoints, problem details, OpenAPI, `/health` |
| `Checkme.BL`, `Checkme.BL.Abstract` | Domain logic and its types (pure code, no I/O) |
| `Checkme.DAL.Abstract` | Persistence interfaces (`IListRepository`, `IStoreRepository`) |
| `Checkme.DAL.Sqlite` | EF Core + SQLite implementation: tables `lists`, `items`, `changes`, `applied_ops` and `stores`, `store_sections`, `store_placements`, `store_applied_ops`; migrations in `Migrations/` |
| `Checkme.Gateway` | Local stack origin (YARP): serves the built client, forwards `/api/v2`, `/health`, `/openapi` to Checkme.API and `/inventory` to InventoryService; with `Accounts:Enabled` also sign-in (test, OpenID Connect, Facebook), households, who may open which list or store, and each household's inventory ([docs/accounts-v1.md](docs/accounts-v1.md)) |
| `Checkme.Sqlite` | What both databases need so that deleted names cannot be read in their files: overwriting, writing the file anew, emptying the log |
| `Checkme.Accounts` | Accounts, sessions, parties, invitations and the document registry for the gateway: EF Core + a SQLite file of its own, tables `accounts`, `sessions`, `parties`, `members`, `invitations`, `documents`, `exports`, `deleted_parties`, `traces`; migrations in `Migrations/` |
| `Checkme.BL.Tests`, `Checkme.DAL.Sqlite.Tests`, `Checkme.API.Tests`, `Checkme.Gateway.Tests` | xUnit tests (domain; repository on a temp SQLite file; in-memory API host; gateway against loopback upstreams and against the real Checkme.API and InventoryService as processes; the latter is built from the checkout beside this one or in `INVENTORY_DIR`, and its test is skipped where there is none, as in CI) |

## Run

```bash
dotnet run --project Checkme.API
```

Listens on http://localhost:5080 (see `Checkme.API/Properties/launchSettings.json`). Pending migrations are applied at startup.

## Configuration

Settings come from `Checkme.API/appsettings.json`, then `appsettings.{Environment}.json`, then environment variables (`:` becomes `__`, e.g. `ConnectionStrings__Checkme`), then command-line arguments.

| Key | Default | Meaning |
| --- | --- | --- |
| `ConnectionStrings:Checkme` | `Data Source=checkme.db` | SQLite file, relative to the working directory. The database runs in WAL mode (set when the database is created and stored in the file), so SQLite keeps `checkme.db-wal` and `checkme.db-shm` next to it: the process needs write access to the file **and its directory**. |
| `ChangeLog:MaxChangesPerList` | `1000` | Changes kept per list (api-v2.md rule 9); older ones are deleted when a write adds new ones. Keep it at 1,000 or more in production. |
| `Cors:AllowedOrigins` | none (Development: `http(s)://localhost:5173`) | Exact browser origins allowed to call the API, e.g. `Cors__AllowedOrigins__0=https://app.example`. Without any, cross-origin calls are refused. |
| `Branding:ProductName` | `Checkme` | Product name of this deployment: `<name> API` is the OpenAPI title, the `service` field of `/health` and the startup log line. Blank means the default. |
| `RateLimiting:PermitLimit` | `300` | Requests per client IP per window; then `429` with `Retry-After`. `/health` is not limited. |
| `RateLimiting:Window` | `00:01:00` | Length of the rate-limit window. |
| `ForwardedHeaders:Enabled` | `false` | Honour `X-Forwarded-For`/`X-Forwarded-Proto` from a loopback peer (one hop), so the rate limit counts per client behind a reverse proxy on the same host. Set by the local stack. |
| `Pictures:MaxBytesPerList` | `52428800` (50 MB) | Bytes the pictures of one list may take together (api-v2.md rule 13); `0` refuses every upload. The files are in a folder beside the database, named after it: `checkme-pictures/` for `checkme.db`. |
| `Access:ApiKey` | none | Key for the gateway's own calls under `/api/internal`, which delete lists and stores and count the bytes of pictures (api-v2.md, "Internal calls"). Not set: these calls do not exist. The gateway has the same key in `Accounts:CheckmeApiKey`. A secret: environment only. |
| `Events:MaxPerClientAndList` | `20` | Event streams one client IP may have open of one list (api-v2.md rule 14); one more gets `429`. |
| `Events:HeartbeatInterval` | `00:00:25` | Time between heartbeat comments on `GET .../events`. |
| `Logging:LogLevel:*` | `Information`; `Microsoft.AspNetCore` and `Microsoft.EntityFrameworkCore` `Warning` | Standard .NET log levels per category. |
| `Logging:Console:FormatterName` | `json` (Development: `simple`) | Console log format: one JSON object per line, UTC timestamps. |
| `ASPNETCORE_ENVIRONMENT` | `Production` | `Development` adds the developer CORS origins and plain-text logs. |

Fixed limits (api-v2.md rule 10): request bodies over 256 KB (a picture: 1 MB) get `413`; a list holds at most 2,000 live items (a further `add` is `rejected` with reason `list_full`); a store holds at most 100 sections and 2,000 placements (`store_full`), and its map 4 to 40 columns and rows. `GET .../changes?since=N` with `N` older than the oldest kept change gets `410`, and the client reloads the list.

### Gateway: accounts

Settings of `Checkme.Gateway` (its own `appsettings.json`, environment variables or arguments). Contract: [docs/accounts-v1.md](docs/accounts-v1.md). A configuration the contract forbids stops the gateway at start with a message naming the setting.

| Key | Default | Meaning |
| --- | --- | --- |
| `Accounts:Enabled` | `false` | Switches accounts on. While off, nothing below is read and the gateway behaves as without them. |
| `Accounts:PublicOrigin` | none, required | The one origin the app is opened at, e.g. `https://app.example`. Changing calls from any other origin are refused. |
| `ConnectionStrings:Accounts` | none, required | SQLite file for accounts, e.g. `Data Source=/path/accounts.db`; created and upgraded at start. Its own file, not that of Checkme.API. |
| `Accounts:AllowInsecureHttp` | `false` | Test hosts only: permits an `http` origin; the session cookie is then without `Secure` and `__Host-`. Refused when `PublicOrigin` is a public address (accounts-v1.md, rule 4). |
| `Accounts:TestSignIn` | `false` | Test hosts only, needs `AllowInsecureHttp`: anyone signs in under any name. Refused together with a real provider and at a public address. |
| `Accounts:Providers:<name>:Authority` | none, required | Address of an OpenID Connect provider, e.g. `https://accounts.google.com`. `<name>` (a-z, 0-9, `-`) is part of the address the provider sends people back to. Not for the name `facebook`, which is Facebook Login. |
| `Accounts:Providers:<name>:ClientId`, `...:ClientSecret` | none, required | As given by the provider (Facebook: App ID and App Secret). The secret belongs in the environment, never in a file of this repo. |
| `Accounts:Providers:<name>:DisplayName` | the name, capitalised | What the app calls the provider. |
| `Accounts:CheckmeApiKey` | none; required at a public address | Checkme.API's `Access:ApiKey`. With it, what is in the lists and stores of a deleted household is deleted in Checkme.API too. Without it that stays there, and the gateway warns at each start. A secret: environment only. |
| `Accounts:CloseUnregistered` | `false` | Closes lists and stores that no household has registered (`404`), such as those from before there were accounts. **Switch it on for a public installation.** It deletes nothing. |
| `Accounts:InventoryApiKey` | none | InventoryService's `Access:ApiKey`; that service needs `Parties:Folder` then. Members reach it under `/parties/{p}/inventory`, and `/inventory` is closed. Not set: no inventory. A secret: environment only. |
| `Accounts:StaffInventory` | `false` | Whether staff of a business reach its inventory. Set it to `true` only with an InventoryService that knows `X-Member-Role: staff` (its task INV-116): an older one takes staff for members and shows them prices. While `false` every inventory call of staff is a `403`. |
| `Accounts:DefaultPlan` | `free` | Plan of every household for which the operator has not chosen one: `free`, `paid` or `unlimited`. The operator chooses with `Checkme.Gateway plans` (docs/local-stack.md, "Plans"). |
| `Accounts:RateLimit:PermitLimit`, `Accounts:RateLimit:Window` | `30`, `00:01:00` | Sign-in and invitation calls (counted together) per client address, as the gateway sees it, per window; then `429` with `Retry-After`. |
| `Accounts:Limits:PartiesPerOwner`, `NewPartiesPerDay`, `DocumentsPerParty`, `SignInsPerHour`, `NewAccountsPerHour` | `10`, `5`, `1000`, `100`, `20` at a public address, else `unlimited` | A number of 1 or more, or `unlimited`. With `DefaultPlan=unlimited` the defaults do not apply either. What each counts: accounts-v1.md, "Limits". |
| `Accounts:Limits:PictureBytesPerParty` | `524288000` (500 MiB) at a public address, else `unlimited` | Bytes the pictures of all lists of a household may take together, ended lists too. Under the same rules as the limits above; needs `Accounts:CheckmeApiKey`. |
| `Accounts:Exports:Folder` | beside the accounts database: `accounts-exports` for `accounts.db` | Where the ZIP files lie in which owners take their data away (accounts-v1.md, "Your data"), each for 24 hours. Made at start, readable by the gateway's user only. They hold everything of a household: keep them out of backups. |
| `Accounts:Exports:KeepFreeBytes` | `1073741824` | An export fails rather than leave less than this free on that disk. |
| `Gateway:TrustedProxies` | none | Read with accounts on or off. Addresses or networks of the reverse proxies in front of the gateway, separated by commas, e.g. `127.0.0.1,::1`. Only from them are `X-Forwarded-For` and `X-Forwarded-Proto` believed. **Set it whenever the gateway is behind a proxy**, or all people count as one address in every limit; and let nobody but the proxy reach the gateway's port. |

A public installation with free photos also needs `Recognition:Included:Plans:none=0` in RecognitionService (accounts-v1.md, "The free photos of an owner"). The gateway sends security headers with every answer (accounts-v1.md, "Headers"); there is nothing to configure.

How to register the app with Google, Facebook, Okta or another provider, and what the log says when a sign-in fails: [docs/sign-in-providers.md](docs/sign-in-providers.md).

## Operations

- **Request log**: one entry per request when it completes (an event stream logs when it closes), category `Checkme.API.Requests`, with the fields `Method`, `Route` (the route template such as `/api/v2/lists/{listId:guid}/ops`, or `-` when nothing matched), `StatusCode`, `ElapsedMs` and `TraceId`. It never holds the raw path or query (list and store IDs grant access), headers, bodies or item names. Raise `Logging:LogLevel:Checkme.API.Requests` to `Warning` to silence it.
- **Backup**: committed writes can sit in `checkme.db-wal` until a checkpoint, so never copy `checkme.db` alone while the app runs. Copy `checkme.db`, `checkme.db-wal` and `checkme.db-shm` together with the app stopped, or take a consistent copy online with `sqlite3 checkme.db "VACUUM INTO '/backup/checkme.db'"` (or the SQLite backup API). Then copy the folder `checkme-pictures/`; a file in it that the database copy does not know, or the other way round, does no harm: such a picture shows as not there. `scripts/sqlite-backup.py pictures` copies exactly those the copy knows.
- **Deleted is deleted**: when a household is deleted, or an account with households only it was in, Checkme.API writes `checkme.db` anew (`VACUUM`) and empties the log `checkme.db-wal`, so that no name of it is left in them. Meanwhile writers wait, and SQLite needs free space for about two more copies of the file: one in its folder for temporary files (`SQLITE_TMPDIR`, else `TMPDIR`, else `/var/tmp`) and one beside the database. Without that space the deletion is tried again until it works. Names deleted or replaced in a list that stays are overwritten too (`PRAGMA secure_delete`), but single traces can stay in unused parts of the file until the next household is deleted or until `sqlite3 checkme.db VACUUM` with the app stopped. Backups keep what they have until newer ones replace them.
- **The accounts database too**: when a household, an account or a member is deleted, the gateway does the same with `accounts.db` and `accounts.db-wal`, right after the call and without making it wait or fail. The same free space is needed. Until it has worked it is tried again, at least once a minute and at the next start; the log then has one warning (`Checkme.Gateway.Accounts.TraceRemover`), and an entry when nothing is left. What stays there of a deleted household are IDs and times, no names: [docs/accounts-v1.md](docs/accounts-v1.md), "Deleted means".
- **Health**: `GET /health` is `200` with `{"status":"Healthy","service":"Checkme API"}` when the database can be written and `503` with status `Unhealthy` otherwise (for example a read-only file or directory, or a missing directory). The probe takes the write lock, creates a table and rolls back, so it keeps nothing. After making a read-only database file writable again, restart the app: SQLite keeps using the read-only handle it already opened. `/health` reports what a connection can do: with connection pooling (the default) the pooled connection keeps its open file handles and `-wal`/`-shm`, so a permission change while the app runs may show neither in writes nor in `/health` until the connection is reopened (restart).

## Local stack

`scripts/stack.sh` builds and runs Checkme.API, InventoryService and the built Check-me client on one origin on the
Engineering node (`Checkme.Gateway`, http://openclaw-engineering:8480), and RecognitionService behind InventoryService,
with online SQLite backups and a restore procedure. Runbook: [docs/local-stack.md](docs/local-stack.md).

The same stack also runs on a test phone (Termux), deployed with `scripts/phone-deploy.sh`: [docs/phone-stack.md](docs/phone-stack.md).

## Endpoints

- `POST /api/v2/lists`, `GET /api/v2/lists/{listId}`, `POST /api/v2/lists/{listId}/ops`, `GET /api/v2/lists/{listId}/changes?since=N`, `PUT` and `GET /api/v2/lists/{listId}/pictures/{pictureId}` - see [docs/api-v2.md](docs/api-v2.md). Errors are RFC 7807 problem documents; malformed input is `400` with an `errors` map.
- `POST /api/v2/stores`, `GET /api/v2/stores/{storeId}` (with `ETag`), `POST /api/v2/stores/{storeId}/ops` - see [docs/stores-v2.md](docs/stores-v2.md).
- `GET /health` - `200` when the database is reachable and writable, `503` otherwise (see Operations).
- `GET /openapi/v2.json` - OpenAPI document, committed as `docs/openapi-v2.json` (a test fails when they differ; regenerate with `CHECKME_UPDATE_OPENAPI=1 dotnet test --filter OpenApiDocumentTests`).

## Schema changes

Change the model in `Checkme.DAL.Sqlite/CheckmeDbContext.cs`, then add a migration (the `dotnet-ef` tool is pinned in `dotnet-tools.json`):

```bash
dotnet tool restore
dotnet dotnet-ef migrations add <Name> --project Checkme.DAL.Sqlite --output-dir Migrations
```

The accounts database works the same way: `Checkme.Accounts/AccountsDbContext.cs` and `--project Checkme.Accounts`.

## Test

```bash
./scripts/check.sh
```

Restores, builds (Release) and runs every test project, then `scripts/test-stack-brand.sh`, which checks with stand-ins
for dotnet, npm and vite which brand the two stack scripts build; exits non-zero on any failure. CI runs the same script.
