# Local stack on the Engineering node (CM-051)

PLAN.md D9: until production hosting is decided (CM-053), the whole platform runs on the Engineering node:
Checkme.API, InventoryService and the built Check-me client, on **one origin**, with SQLite on local disk and
online backups. nginx and caddy are not installed, so the origin is a small .NET gateway in this repo
(`Checkme.Gateway`, YARP).

```
browser / Playwright container
        |  http://openclaw-engineering:8480   (0.0.0.0:STACK_PORT, the only port on the network)
        v
  Checkme.Gateway ---- /                  built client (app/client), app shell for other GET paths
        |  -------- /api/v2/**, /health, /openapi/**   -> Checkme.API      127.0.0.1:CHECKME_PORT (5480)
        |  -------- /inventory/**  (prefix removed)    -> InventoryService 127.0.0.1:INVENTORY_PORT (5481)
        `  -------- /gateway/health                       the gateway itself
```

- `/api/v1/...` and any other path under `/api`, `/inventory`, `/openapi`, `/health` or `/gateway` that no route
  matches is a bare `404`, never the app shell.
- The client is built with an empty `VITE_API_BASE`, so it calls its own origin; the build fails if it still
  mentions the production host. In the client's inventory settings (CM-040) the InventoryService URL is
  `http://openclaw-engineering:8480/inventory` and the key is `INVENTORY_API_KEY` from `config/secrets.env`.
- Checkme.API runs with `ForwardedHeaders:Enabled=true`: it takes the client IP from the gateway's
  `X-Forwarded-For` (trusted from loopback only), so the rate limit still counts per browser, not per gateway.
- Cache headers: `/assets/*` (fingerprinted by Vite) `public, max-age=31536000, immutable`; everything else,
  including `index.html` and the service worker, `no-cache`, so a new build reaches browsers.
- The origin is plain HTTP and not `localhost`, so browsers treat it as an insecure context: no service worker
  (the PWA install and offline start of CM-035 need HTTPS or localhost) and no camera for the scanner. The rest of
  the app works. The e2e smoke below needs both, so its browser uses `http://127.0.0.1:STACK_PORT` on the node.
- Which client is built is the brand (see Brand): by default the home brand `domako`, so the stack shows Domako.

## Commands

All from the Checkme.API checkout; nothing needs root or system packages (.NET SDK 10, Node 24, Python 3).

| Command | What it does |
| --- | --- |
| `scripts/stack.sh build` | Exports each repo with `git archive` (default `HEAD`; `CHECKME_API_REF=WORKTREE` takes this working tree), publishes Checkme.API, Checkme.Gateway and InventoryService **self-contained** (`linux-x64`, no runtime needed), builds the client of `CHECKME_BRAND` with `npm ci` + Vite, all into `app.next/`. The checkouts get no build output; a build that fails leaves `app.next/` and the running stack as they were. |
| `scripts/stack.sh start` | Takes `app.next/` into use (the previous build is kept in `app.prev/`), starts the three processes detached (`setsid`), waits for `/health` through the gateway. |
| `scripts/stack.sh stop` | Stops gateway, InventoryService, Checkme.API (TERM, KILL after 15 s). A clean stop checkpoints the SQLite `-wal` files. |
| `scripts/stack.sh restart` / `up` | Stop + start / build + stop + start. |
| `scripts/stack.sh status` | Processes, health through the gateway, build info. Exit 3 when a process is down. |
| `scripts/stack.sh backup` | Online copy of both databases into `backups/<UTC time>/` (see Backup). |
| `scripts/stack.sh restore DIR` | Restore from a backup folder (see Restore). |
| `scripts/stack.sh smoke [BASE_URL]` | Health and inventory routes, then Check-me's Playwright e2e tests (two browsers on one list, offline add arrives once; scanning with a fake camera; the brand's name and feature switches) against the running stack, for the brand in `app/BUILD_INFO`. Without `BASE_URL` the routes are checked on `http://openclaw-engineering:STACK_PORT` and on `http://127.0.0.1:STACK_PORT`, and the browser uses the second. The tests come from the Check-me checkout's working tree. The lists they make stay in the database. Needs `npm ci` done in the Check-me checkout. |

The processes do not restart by themselves and do not survive a container restart: run `scripts/stack.sh start`
again.

## Folder layout (shared with INV-060)

`$CHECKME_STACK_DIR`, default `~/checkme-stack`:

| Path | Content |
| --- | --- |
| `config/stack.env` | Settings, created from `deploy/local/stack.env.sample` (ports, brand, rate limit, backups kept, source repos and revisions). No secrets. |
| `config/secrets.env` | `INVENTORY_API_KEY`, generated on first use, mode 600. Never commit or paste it. |
| `app/checkme-api/`, `app/inventory/`, `app/gateway/` | Self-contained publish output; each process runs with its folder as working directory. |
| `app/client/` | Built client (Vite `dist/`). |
| `app/BUILD_INFO` | Build time, the commit of each repo, the brand (`brand`) and its product name (`product_name`). |
| `app.next/`, `app.prev/` | Build waiting for the next start; the build before the current one. |
| `data/checkme.db`, `data/inventory.db` (+ `-wal`, `-shm`) | The databases (WAL mode). Folder mode 700. |
| `backups/<yyyymmddThhmmssZ>/{checkme,inventory}.db` | Backups, newest `BACKUP_KEEP` (14) kept. |
| `logs/<service>.log` | stdout/stderr of each process (JSON lines for Checkme.API), truncated at each start. |
| `run/<service>.pid` | PIDs of the running processes. |

INV-060 (InventoryService release packaging) should keep this layout for InventoryService on the node: publish
output in `app/inventory/`, database `data/inventory.db`, key in `config/secrets.env`. Its own backup script can
replace the call here as long as it writes `backups/<time>/inventory.db`.

## Configuration

`config/stack.env` (sample: [deploy/local/stack.env.sample](../deploy/local/stack.env.sample)); a variable set in
the environment wins over the file. The script passes settings to the apps as environment variables:

| App | Settings |
| --- | --- |
| Checkme.API | `ASPNETCORE_URLS=http://127.0.0.1:CHECKME_PORT`, `Branding__ProductName` (`CHECKME_PRODUCT_NAME`, else the built brand's name), `ConnectionStrings__Checkme=Data Source=data/checkme.db`, `ForwardedHeaders__Enabled=true`, `RateLimiting__PermitLimit`, `RateLimiting__Window`, `ChangeLog__MaxChangesPerList` (README "Configuration") |
| InventoryService | `ASPNETCORE_URLS=http://127.0.0.1:INVENTORY_PORT`, `Branding__ProductName` (`INVENTORY_PRODUCT_NAME`, else the built brand's name), `ConnectionStrings__Inventory=Data Source=data/inventory.db`, `Access__ApiKey` from `secrets.env` |
| Checkme.Gateway | `ASPNETCORE_URLS=http://STACK_BIND:STACK_PORT`, `Gateway__ClientRoot=app/client`, `ReverseProxy__Clusters__checkme__Destinations__local__Address`, `ReverseProxy__Clusters__inventory__Destinations__local__Address` (routes in `Checkme.Gateway/appsettings.json`) |

All run with `ASPNETCORE_ENVIRONMENT=Production`. No CORS origin is configured: client and APIs share the origin.

## Brand

`CHECKME_BRAND` in `config/stack.env` names the brand the client is built for: a folder `brand/<name>/` in the
Check-me repo at `CHECKME_CLIENT_REF` (that repo's README, "Brands"). Unset or empty means `domako`, the home brand
(PLAN.md D17), also in a `stack.env` from before this setting existed. A name without a folder stops the build
before anything is published, and lists the brands there are:

```
stack: unknown brand CHECKME_BRAND=nope: the client at 83bd35a... has no folder brand/nope (brands: default domako sample)
```

Checkme.API and InventoryService go by the brand's `name` (`/health` answers `Domako API`), unless
`CHECKME_PRODUCT_NAME` or `INVENTORY_PRODUCT_NAME` is set. A `stack.env` copied from an older sample may still
contain `CHECKME_PRODUCT_NAME=Checkme`; remove that line to let the name follow. The names come from the build in
use, not from `stack.env`, so a changed `CHECKME_BRAND` does nothing until the next `scripts/stack.sh up`.

**Back to the default brand:** set `CHECKME_BRAND=default` in `config/stack.env` and run `scripts/stack.sh up`. The
client is then the plain Check-me app and both services are called `Check-me`; for the names from before brands, also
set `CHECKME_PRODUCT_NAME=Checkme` and `INVENTORY_PRODUCT_NAME=Inventory`. To return, set `CHECKME_BRAND=domako` and
run `up` again. The brand changes no data: the databases, the lists' links and what browsers keep are the same in
every brand. A browser may show the old tab icon for a while, because it caches `favicon.ico` by itself.

## Run a second branded instance

One deployment per brand (PLAN.md D15): a second instance shares nothing with the first. It is the same stack
in its own folder:

- **Own database:** `CHECKME_STACK_DIR` names a new folder, so it gets its own `data/`, `backups/`, `logs/` and
  InventoryService key.
- **Own origin:** its own `STACK_PORT` (a different port is a different origin to the browser, so local copies
  stay apart), and its own `CHECKME_PORT` and `INVENTORY_PORT`, because the first stack holds the defaults.
- **Own client build:** `build` writes the client into that folder. `CHECKME_CLIENT_DIR` / `CHECKME_CLIENT_REF`
  choose what it is built from and `CHECKME_BRAND` picks the brand folder in it, which gives the client its name,
  icons, colours and features, and both services their name (see Brand).

```
export CHECKME_STACK_DIR=~/brand-stack
mkdir -p "$CHECKME_STACK_DIR/config"
cp deploy/local/stack.env.sample "$CHECKME_STACK_DIR/config/stack.env"
# in that stack.env: CHECKME_BRAND=listly (a folder brand/listly/ in Check-me, name "Listly"), STACK_PORT=8580, CHECKME_PORT=5580, INVENTORY_PORT=5581
scripts/stack.sh up
curl -s http://127.0.0.1:8580/health      # {"status":"Healthy","service":"Listly API"}
```

Keep `CHECKME_STACK_DIR` set for every later command (`status`, `stop`, `backup`, `restore`, `smoke`); without
it they act on the default stack. A backup schedule needs its own entry with the variable set.

## Backup

`scripts/stack.sh backup` uses the SQLite online backup API (`scripts/sqlite-backup.py`, Python standard
library; there is no `sqlite3` command on the node) while the apps keep running. The copy includes committed pages
that still sit in the `-wal` file, is written to a `.partial` file and renamed when complete, passes
`PRAGMA integrity_check`, and is one self-contained file (no `-wal`/`-shm`). Never copy `data/*.db` with `cp`
while the stack runs: most recent writes live in `-wal` (in the drill below `checkme.db` itself was 4 KB with all
data in a 1.6 MB `-wal`).

Schedule it with cron, for example daily at 03:15:

```
15 3 * * * /home/openclaw/workspaces/Checkme.API/scripts/stack.sh backup >>/home/openclaw/checkme-stack/logs/backup.log 2>&1
```

Backups stay on the same disk as the data: copy `backups/` elsewhere if the node's disk itself must be survivable.

## Restore

`scripts/stack.sh restore ~/checkme-stack/backups/<time>` does these steps; by hand they are the same:

1. Check both backup files: `python3 scripts/sqlite-backup.py check <backup>/checkme.db` (and `inventory.db`) must
   print `integrity=ok`. If not, stop: nothing has changed yet.
2. `scripts/stack.sh stop` (if running).
3. Move the current `data/checkme.db`, `data/inventory.db` **and their `-wal`/`-shm` files** to
   `data/pre-restore-<time>/`. A stale `-wal` next to a restored file would be replayed into it.
4. Copy the backup files to `data/` (via a temporary name, then rename), mode 600.
5. `scripts/stack.sh start` (it was running before) and check `scripts/stack.sh status`.

Delete `data/pre-restore-*` once the restored state is confirmed. To restore only one database by hand, do steps 2-5
for that file only.

**After a restore, list versions go back in time.** A browser that already saw a later version of a list keeps its
local copy and asks for changes after its own (higher) version, which the server does not have yet; it misses
changes until the list passes that version again. After a restore, tell users to reopen the app with cleared site
data (or open the list link in a fresh browser profile). InventoryService's intake cursor has the same issue: an
intake cursor ahead of the restored list version needs resetting.

## Restore drill (2026-12-14, on the node)

Stack built from Checkme.API working tree (CM-051), Check-me `77ed291`, InventoryService `b0b6ea5`.

1. Seeded through the gateway: a new list with `milk`, `bread`, `eggs` (version 3); InventoryService location
   `Pantry`.
2. `scripts/stack.sh backup` with the stack running, started together with a loop of 40 further adds (the copy
   holds the state before them):
   `checkme.db: integrity=ok journal_mode=wal applied_ops=6 changes=6 items=6 lists=2` (the second list is the
   smoke test's), `inventory.db: integrity=ok journal_mode=wal Locations=1`.
3. After the backup: the list was at version 43 with 43 items; added location `Fridge` (locations: Pantry, Fridge).
4. `scripts/stack.sh restore ~/checkme-stack/backups/20261214T094945Z`: both checks ok, stack stopped, old files
   moved to `data/pre-restore-20261214T094958Z/` (the clean stop had checkpointed them: no `-wal` left), restored,
   started.
5. Result: the list is at version 3 with `bread, eggs, milk`; locations `Pantry` only; `/health` 200; a new add
   got version 4 and `changes?since=3` returned exactly that change.
