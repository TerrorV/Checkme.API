# Local stack on the Engineering node (CM-051)

PLAN.md D9: until production hosting is decided (CM-053), the whole platform runs on the Engineering node:
Checkme.API, InventoryService and the built Check-me client, on **one origin**, with SQLite on local disk and
online backups. RecognitionService (PLAN.md D19) runs beside them, for InventoryService only. nginx and caddy are not installed, so the origin is a small .NET gateway in this repo
(`Checkme.Gateway`, YARP).

```
browser / Playwright container
        |  http://openclaw-engineering:8480   (0.0.0.0:STACK_PORT, the only port on the network)
        v
  Checkme.Gateway ---- /                  built client (app/client), app shell for other GET paths
        |  -------- /api/v2/**, /health, /openapi/**   -> Checkme.API      127.0.0.1:CHECKME_PORT (5480)
        |  -------- /inventory/**  (prefix removed)    -> InventoryService 127.0.0.1:INVENTORY_PORT (5481)
        |                                                       `--> RecognitionService 127.0.0.1:RECOGNITION_PORT (5482)
        `  -------- /gateway/health                       the gateway itself
```

- `/api/v1/...` and any other path under `/api`, `/inventory`, `/openapi`, `/health` or `/gateway` that no route
  matches is a bare `404`, never the app shell.
- The client is built with an empty `VITE_API_BASE`, so it calls its own origin; the build fails if it still
  mentions the production host. In the client's inventory settings (CM-040) the InventoryService URL is
  `http://openclaw-engineering:8480/inventory` and the key is `INVENTORY_API_KEY` from `config/secrets.env`.
- That is the stack without accounts, the default. With them, `/accounts/v1/**` signs people in, `/inventory/**` is closed
  and a household's inventory is at `/parties/<household>/inventory/**` (see Accounts).
- RecognitionService listens on loopback and the gateway has no route to it. The app reaches it through
  `/inventory/api/recognition...` (see Photo recognition).
- Checkme.API runs with `ForwardedHeaders:Enabled=true`: it takes the client IP from the gateway's
  `X-Forwarded-For` (trusted from loopback only), so the rate limit still counts per browser, not per gateway.
- Cache headers: `/assets/*` (fingerprinted by Vite) `public, max-age=31536000, immutable`; everything else,
  including `index.html` and the service worker, `no-cache`, so a new build reaches browsers.
- The origin is plain HTTP and not `localhost`, so browsers treat it as an insecure context: no service worker
  (the PWA install and offline start of CM-035 need HTTPS or localhost) and no camera for the scanner. The rest of
  the app works. The e2e smoke below needs both, so its browser uses an address on `127.0.0.1` on the node.
- Which client is built is the brand (see Brand): by default the home brand `home`, so the stack shows Restock.

## Commands

All from the Checkme.API checkout; nothing needs root or system packages (.NET SDK 10, Node 24, Python 3).

| Command | What it does |
| --- | --- |
| `scripts/stack.sh build` | Exports each repo with `git archive` (default `HEAD`; `CHECKME_API_REF=WORKTREE` takes this working tree), publishes Checkme.API, Checkme.Gateway, InventoryService and RecognitionService **self-contained** (`linux-x64`, no runtime needed), builds the client of `CHECKME_BRAND` with `npm ci` + Vite, all into `app.next/`. The checkouts get no build output; a build that fails leaves `app.next/` and the running stack as they were. |
| `scripts/stack.sh start` | Takes `app.next/` into use (the previous build is kept in `app.prev/`), starts the four processes detached (`setsid`), waits for the health of each and for `/health` through the gateway. A build from before CM-086 has no RecognitionService and does not start: run `up`. |
| `scripts/stack.sh stop` | Stops gateway, InventoryService, RecognitionService, Checkme.API (TERM, KILL after 15 s). A clean stop checkpoints the SQLite `-wal` files. |
| `scripts/stack.sh restart` / `up` | Stop + start / build + stop + start. |
| `scripts/stack.sh status` | Processes, health, whether photo recognition is ready (`no_key`: no API key entered yet; with accounts on, what a household that has just been made would be told), whether barcodes are looked up, build info. Exit 3 when a process is down. |
| `scripts/stack.sh backup` | Online copy of the databases, of the pictures and of the households' inventories into `backups/<UTC time>/`, and of the key ring into `backups-keyring/<UTC time>.tar` (see Backup). |
| `scripts/stack.sh restore DIR` | Restore from a backup folder (see Restore). |
| `scripts/stack.sh first-household OWNER NAME [LIST]` | With accounts on: gives the inventory from before accounts, and a list, to a household (see Accounts). |
| `scripts/stack.sh plans`, `plans set HOUSEHOLD PLAN` | With accounts on: lists the households and their plans, or gives one household a plan (see Plans). |
| `scripts/stack.sh smoke [BASE_URL]` | Health and inventory routes, and that the app is told what RecognitionService says while its port is closed to the network (with accounts on, that a new household can use the included key in all four modes when it is switched on, and has none when it is not), and that it is told whether barcodes are looked up; then Check-me's Playwright e2e tests (two browsers on one list, offline add arrives once; scanning with a fake camera; the brand's name and feature switches) against the running stack, for the brand in `app/BUILD_INFO`. Without `BASE_URL` the routes are checked on `http://openclaw-engineering:STACK_PORT` and on `http://127.0.0.1:STACK_PORT`, and the browser uses a free port on `127.0.0.1` from which `scripts/smoke-clients.py` passes each connection on from another address of the node (`127.0.0.0/8`). The tests stand for many people; as one client they would use up `CHECKME_RATE_LIMIT`, which stays as it is for everybody. With a `BASE_URL` the browser goes there directly for the tests of the stack's setting and counts as one client, so with the default limits tests fail with `429`: of Checkme.API with accounts off, of signing in (30 calls a minute) with accounts on, where it must also be `CHECKME_PUBLIC_ORIGIN`. The tests come from the Check-me checkout's working tree. Each test runs in the setting it is meant for, whatever that of the stack is: for the tests of the other setting `smoke` starts a gateway on loopback in front of the same services, until the tests are done. With accounts off that one has accounts in a temporary database and no inventory, so the tests of a household's inventory are skipped; with accounts on all tests run, those of accounts through a second gateway on the same accounts, because the stack's own takes changes from its one address only. The lists the tests make stay in the databases, and with accounts on the accounts and households too. Needs `npm ci` done in the Check-me checkout. |

The processes do not restart by themselves and do not survive a container restart: run `scripts/stack.sh start`
again.

## Folder layout (shared with INV-060)

`$CHECKME_STACK_DIR`, default `~/checkme-stack`:

| Path | Content |
| --- | --- |
| `config/stack.env` | Settings, created from `deploy/local/stack.env.sample` (ports, brand, rate limit, backups kept, source repos and revisions). No secrets. |
| `config/secrets.env` | `CHECKME_API_KEY` (the gateway's key for Checkme.API, with which it deletes what was in the lists of a deleted household), `INVENTORY_API_KEY`, `RECOGNITION_SERVICE_KEY` (InventoryService's key for RecognitionService) and `RECOGNITION_ADMIN_KEY`, mode 600. Each is generated when the file has no line for it, also in an existing file. Never commit or paste them. |
| `config/included.key` | Only for `RECOGNITION_INCLUDED=on`: the API key households may use (see The included key). You make it, mode 600. In no backup. |
| `config/recognition.json` | The engines, models and prices photo recognition offers. No key. Created at the first start from RecognitionService's `samples/claude.json`. |
| `app/checkme-api/`, `app/inventory/`, `app/recognition/`, `app/gateway/` | Self-contained publish output; each process runs with its folder as working directory. |
| `app/client/` | Built client (Vite `dist/`). A folder `business/` in it is the second app, served at `/business/` (accounts-v1.md, "The second app"). |
| `app/BUILD_INFO` | Build time, the commit of each repo, the brand (`brand`) and its product name (`product_name`). |
| `app.next/`, `app.prev/` | Build waiting for the next start; the build before the current one. |
| `data/checkme.db`, `data/inventory.db` (+ `-wal`, `-shm`) | The databases (WAL mode). Folder mode 700. |
| `data/accounts.db` (+ `-wal`, `-shm`) | With accounts on: accounts, sessions, households and which lists and stores are theirs. |
| `data/accounts-exports/` | With accounts on: the files in which owners take their data away, for 24 hours each. In no backup; may be deleted while the gateway is stopped, the exports are then gone. |
| `data/parties/<household ID>.db` | With accounts on: the inventory of each household. Folder mode 700, files 600. `given-inventory.json` there says which household got `inventory.db`. |
| `data/checkme-pictures/` | The pictures of list items, one file each, made with the first one. The file names say nothing; `checkme.db` knows which is which. |
| `data/recognition/recognition.db` | RecognitionService's settings and usage, and the engine keys, encrypted. Folder mode 700. |
| `data/recognition-keys/` | The key ring that decrypts them. Folder mode 700. Beside the database's folder, because the service refuses a key ring in or below it. |
| `backups/<yyyymmddThhmmssZ>/{checkme,inventory,recognition,accounts}.db` | Backups, newest `BACKUP_KEEP` (14) kept. |
| `backups/<yyyymmddThhmmssZ>/parties/` | The inventories of the households `accounts.db` beside it knows of. |
| `backups/<yyyymmddThhmmssZ>/checkme-pictures/` | The pictures `checkme.db` beside it knows of. |
| `backups-keyring/<yyyymmddThhmmssZ>.tar` | The key ring that belongs to the backup of the same name; deleted with it. |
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
| Checkme.API | `ASPNETCORE_URLS=http://127.0.0.1:CHECKME_PORT`, `Branding__ProductName` (`CHECKME_PRODUCT_NAME`, else the built brand's name), `ConnectionStrings__Checkme=Data Source=data/checkme.db`, `ForwardedHeaders__Enabled=true`, `RateLimiting__PermitLimit`, `RateLimiting__Window`, `ChangeLog__MaxChangesPerList`, `Pictures__MaxBytesPerList`, `Access__ApiKey` (`CHECKME_API_KEY`) (README "Configuration") |
| InventoryService | `ASPNETCORE_URLS=http://127.0.0.1:INVENTORY_PORT`, `Branding__ProductName` (`INVENTORY_PRODUCT_NAME`, else the built brand's name), `ConnectionStrings__Inventory=Data Source=data/inventory.db`, `Access__ApiKey` from `secrets.env`, `Recognition__ServiceUrl=http://127.0.0.1:RECOGNITION_PORT`, `Recognition__ServiceKey` (`RECOGNITION_SERVICE_KEY`), `ProductLookup__Enabled` (`true` with `PRODUCT_LOOKUP=on`), `ProductLookup__Contact` (`PRODUCT_LOOKUP_CONTACT`) |
| RecognitionService | `--urls http://127.0.0.1:RECOGNITION_PORT`, `ConnectionStrings__Recognition=Data Source=data/recognition/recognition.db`, `KeyRing__Folder=data/recognition-keys`, `Access__ServiceKeys__inventory` (`RECOGNITION_SERVICE_KEY`), `Access__AdminKey` (`RECOGNITION_ADMIN_KEY`); `config/recognition.json` is copied to its `appsettings.Production.json` at each start |
| Checkme.Gateway | `ASPNETCORE_URLS=http://STACK_BIND:STACK_PORT`, `Gateway__ClientRoot=app/client`, `ReverseProxy__Clusters__checkme__Destinations__local__Address`, `ReverseProxy__Clusters__inventory__Destinations__local__Address` (routes in `Checkme.Gateway/appsettings.json`) |

With `CHECKME_ACCOUNTS=test` these differ:

| App | Settings |
| --- | --- |
| InventoryService | `Parties__Folder=data/parties` instead of `ConnectionStrings__Inventory`, `Checkme__BaseUrl=http://127.0.0.1:CHECKME_PORT/`, `Intake__PollInterval` (`INVENTORY_POLL_INTERVAL`, 10 s) |
| RecognitionService | also `Access__PartyManagers__0=inventory`; with `RECOGNITION_INCLUDED=on` also `Recognition__Included__...` and `Recognition__Engines__<engine>__ApiKey` (see The included key) |
| Checkme.Gateway | also `Accounts__Enabled`, `Accounts__TestSignIn` and `Accounts__AllowInsecureHttp` `=true`, `Accounts__PublicOrigin` (`CHECKME_PUBLIC_ORIGIN`), `Accounts__CheckmeApiKey` (`CHECKME_API_KEY`), `Accounts__InventoryApiKey` (`INVENTORY_API_KEY`), `Accounts__StaffInventory` (`true` when the InventoryService in the build knows staff, INV-116; with an older one `start` says that staff have no inventory), `Accounts__DefaultPlan` (`CHECKME_DEFAULT_PLAN`, `unlimited`), `ConnectionStrings__Accounts=Data Source=data/accounts.db` |

Not set here, because this stack is not public: `Accounts__CloseUnregistered` (lists from before accounts stay open by their links) and the
limits. A public installation switches `Accounts__CloseUnregistered=true` on (README, "Gateway: accounts").

All run with `ASPNETCORE_ENVIRONMENT=Production`. No CORS origin is configured: client and APIs share the origin.

## Brand

`CHECKME_BRAND` in `config/stack.env` names the brand the client is built for: a folder `brand/<name>/` in the
Check-me repo at `CHECKME_CLIENT_REF` (that repo's README, "Brands"). Unset or empty means `home`, the home brand
(PLAN.md D17 and D37), also in a `stack.env` from before this setting existed. Its folder was called `domako` before D37: a
`stack.env` that still says so builds `home`, and the build says that in one line. A name without a folder stops the build
before anything is published, and lists the brands there are:

```
stack: unknown brand CHECKME_BRAND=nope: the client at 83bd35a... has no folder brand/nope (brands: default home sample)
```

Checkme.API and InventoryService go by the brand's `name` (`/health` answers `Restock API`), unless
`CHECKME_PRODUCT_NAME` or `INVENTORY_PRODUCT_NAME` is set. A `stack.env` copied from an older sample may still
contain `CHECKME_PRODUCT_NAME=Checkme`; remove that line to let the name follow. The names come from the build in
use, not from `stack.env`, so a changed `CHECKME_BRAND` does nothing until the next `scripts/stack.sh up`.

**Back to the default brand:** set `CHECKME_BRAND=default` in `config/stack.env` and run `scripts/stack.sh up`. The
client is then the plain Check-me app and both services are called `Check-me`; for the names from before brands, also
set `CHECKME_PRODUCT_NAME=Checkme` and `INVENTORY_PRODUCT_NAME=Inventory`. To return, set `CHECKME_BRAND=home` and
run `up` again. The brand changes no data: the databases, the lists' links and what browsers keep are the same in
every brand. A browser may show the old tab icon for a while, because it caches `favicon.ico` by itself.

## Accounts

Accounts and households ([accounts-v1.md](accounts-v1.md)) are off until `config/stack.env` says so. A `stack.env` from
before CM-096 has no line for it; add it:

```
CHECKME_ACCOUNTS=test
```

Then run `scripts/stack.sh up`, or `restart` when the build is from CM-100 or later. `off` or no line means off.

- **Test sign-in lets anyone in under any name**, also under yours: whoever can open the address can read and change every
  household. It is for this test stack on a trusted network only. Real providers come with CM-106.
- **The app works at one address only**, `CHECKME_PUBLIC_ORIGIN`, by default `http://openclaw-engineering:STACK_PORT`.
  At any other, `http://127.0.0.1:8480` too, signing in and changes are refused (`403`, `bad_origin`).
- The address and key of the inventory are gone from the app: members reach their household's inventory by being signed in.
- Whether the ticked items of a list go to the inventory is a switch on that list, under "Lists and stores".
- Photo recognition is set up per household, by its owner in the app. The key entered for the stack before is not used for
  households, so the photo button is gone until an owner enters one. The admin key is not needed for that. Or let all
  households use one key of yours: [The included key](#the-included-key).

**Give today's inventory and a list to a first household**, once accounts are on in `stack.env`:

```
scripts/stack.sh first-household "Ana" "Our home" "http://openclaw-engineering:8480/#/l/<list ID>"
```

The first argument is the name to sign in with, the second the household, the third (optional) a list, as its link or ID. The
command

1. makes a backup, and starts the stack with accounts if it does not run that way;
2. signs in under that name and makes the household, unless that person already owns one of that name;
3. stops the stack, copies `data/inventory.db` to the household and starts it again;
4. checks that every row arrived, that the movements add up to the same as before, and that the household is shown all
   items. If not, the copy is moved to `data/failed-household-<time>/`;
5. registers the list. As the app does with a list that others may have the link of, it stays open to anyone with the link; change
   that under "Who can open it". It is called "Shopping list" and does not feed the inventory until a member switches that on.

`data/inventory.db` is only read and stays as it is. Run again, the command changes nothing that is done already. It refuses,
and changes no stock, when the household has an inventory of its own, when another household got this one, and when
`inventory.db` was changed since, with accounts off. Other lists can be added in the app, on a device that knows them.

**Back to no accounts:** set `CHECKME_ACCOUNTS=off` and run `restart`. The stack then has `data/inventory.db` again, as it was
before accounts, without what households did since. All lists are open again to anyone who has their ID, those for members only too.
Nothing of the accounts is deleted; with `test` it is all there again. What was in the lists and stores of a household that was deleted is gone
for good; only backups have it until newer ones replace them.

### Plans

Every household has a plan, `free`, `paid` or `unlimited` ([accounts-v1.md](accounts-v1.md), "Plans"). The gateway tells
InventoryService with every call; how many photos a plan allows is under [The included key](#the-included-key). Members see their plan; only the operator changes it,
with a command on this machine. It works while the stack runs and counts from the household's next call on:

```
$ scripts/stack.sh plans
2 household(s); plan by default: unlimited
0b0f9a52-6a0e-4a39-8d0c-0d1f6f0f4c11  unlimited (default)  Our home (owner: Ana)
5d7c2b1e-90f4-4f0a-b7a3-2f7f0a6f3e02  free                 Shop (owner: Boris, Clara)

$ scripts/stack.sh plans set 0b0f9a52-6a0e-4a39-8d0c-0d1f6f0f4c11 paid
Household 0b0f9a52-6a0e-4a39-8d0c-0d1f6f0f4c11, Our home: the plan was unlimited (default) and is now paid.
```

An unknown plan or household is refused with exit code 1 and changes nothing. The list shows names: do not paste it anywhere public.

`(default)`: nobody has chosen a plan for the household, so it has that of `CHECKME_DEFAULT_PLAN` in `config/stack.env`. Without
such a line that is `unlimited`, because this stack is for testing (owner 2026-12-28); the gateway by itself, without this script, says
`free`. To see the app as a household on another plan sees it, give one household that plan, or all of them with one of these lines:

```
CHECKME_DEFAULT_PLAN=free
CHECKME_DEFAULT_PLAN=paid
```

That goes for new households and for those from before there were plans; after changing the line run
`scripts/stack.sh restart`. A household that was given a plan keeps it, whatever the line says.

Free photos are for a person, not a household: of the free households somebody owns, the one they came into first has the photos,
and the others have none, although the list above and the app say `free` for them too. The choice stays for the month once something was
changed in one of the inventories ([accounts-v1.md](accounts-v1.md), "The free photos of an owner"). To try photos in a second household of the same
person, give it `paid` or `unlimited`. The limits on households, lists and sign-ins are off here, because the address is not public; a
line such as `export Accounts__Limits__PartiesPerOwner=2` before `scripts/stack.sh start` switches one on.

Without the script it is `Checkme.Gateway plans` with the environment variables the gateway itself runs with.

## Photo recognition

The stack comes without access to an AI provider. Until somebody enters an API key, `GET /api/capabilities` of
InventoryService says `recognition: false`, the app shows no photo button, and everything else works.

**The admin key** protects the settings of photo recognition, on top of the InventoryService key. It is
`RECOGNITION_ADMIN_KEY` in `config/secrets.env`:

```
grep RECOGNITION_ADMIN_KEY ~/checkme-stack/config/secrets.env
```

Give it only to whoever may decide where photos go and who pays. To change it, edit the line (at least 16
characters) and run `scripts/stack.sh restart`.

**Before entering a key** read RecognitionService's README, "Your own key (BYOK)". In short: it is an API key from
the Claude Console, not a Claude login; the key's owner pays for every photo, and the photos go to Anthropic; set a
spending limit there first.

**Enter it in the app** (screen of CM-087; until that is built, use the commands below): open the inventory section,
then the photo recognition settings, type the admin key, enter the API key at the engine `claude`, save, and run the
test. The app keeps neither key.

**Or from the node's shell:**

```
. ~/checkme-stack/config/secrets.env
engine=http://127.0.0.1:8480/inventory/api/recognition/settings/engines/claude
admin() { curl -H "X-Api-Key: $INVENTORY_API_KEY" -H "X-Admin-Key: $RECOGNITION_ADMIN_KEY" "$@"; }
read -rsp 'API key: ' KEY
printf '{"key":"%s"}' "$KEY" | admin -X PUT --json @- $engine/key; unset KEY
admin -X POST $engine/test       # a real call, costs a few tokens; {"ok":true} is what you want
admin -X DELETE $engine/key      # removes the key again
```

A key counts at once, without a restart. The app asks whether photo recognition is ready when a list opens.
`scripts/stack.sh status` shows RecognitionService's own answer.

**Other engines, models or prices:** edit `config/recognition.json` and run `scripts/stack.sh restart`
(RecognitionService's README, "Configuration"; its `samples/ollama.json` is for a local Ollama). The file is yours: a
new build does not change it, so compare the prices with the sample now and then. Its `Urls` has no effect here. Keep
its `Timeout` at one minute or less, because InventoryService waits 75 seconds for an answer.

### The included key

With accounts on, all households can recognise photos with one key of yours, without any setup of their own. It is off until you
switch it on. **You pay for every photo then**, test sign-in lets anyone who can open the address make a household, and the photos
go to the provider under your agreement with it: set a spending limit there first.

1. Put the key into a file of its own, which only you can read. This way it is neither on the screen nor in the shell's history:

   ```
   (umask 077; read -rsp 'API key: ' KEY; printf '%s\n' "$KEY" >~/checkme-stack/config/included.key)
   ```

2. In `config/stack.env`:

   ```
   CHECKME_ACCOUNTS=test
   RECOGNITION_INCLUDED=on
   ```

3. `scripts/stack.sh restart`, or `up` when the build is from before REC-011. When the file is missing, can be read by others or
   holds more than one word, or when `RECOGNITION_SHELF_MODEL` is not a model of the engine, the command says so and leaves the
   running stack alone. `status` then shows
   `photo recognition of a new household: {"ready":true,"modes":["item","receipt","cart","shelf"],...}`.

A household that had entered a key of its own before stays on that; its owner can switch. `RECOGNITION_INCLUDED=off` and
`restart` end the offer.

| Line in `config/stack.env` | Without it | Meaning |
| --- | --- | --- |
| `RECOGNITION_FREE_PHOTOS` | `10` | Photos a month for each owner, in one of their households on the plan `free` (see [Plans](#plans)), a number or `unlimited` |
| `RECOGNITION_PAID_PHOTOS` | `100` | The same for `paid`. The plan `unlimited` has no limit of its own |
| `RECOGNITION_TOTAL_PHOTOS` | `5000` | The most photos a month for all households together, those on `unlimited` too; a number or `unlimited` |
| `RECOGNITION_TOTAL_COST` | `20` | The same for the estimated cost, in the currency of `config/recognition.json` (USD). A number needs a price there for both models |
| `RECOGNITION_INCLUDED_ENGINE` | `claude` | The engine in `config/recognition.json` that the key is for; letters, digits and `_` |
| `RECOGNITION_INCLUDED_MODEL` | `claude-haiku-5-5` | The model for a single item, a receipt and a cart, one of that engine's `Models` |
| `RECOGNITION_SHELF_MODEL` | `claude-sonnet-5-6` | The model that finds products on a photo of a shelf, also one of that engine's `Models`. With another engine than `claude` this line is needed |

**What a photo costs** (RecognitionService's estimate, prices of 2026-12-23, its `docs/reviews/trial-REC-012-shelf.md`): about 2 US cents
for a shelf with `claude-sonnet-5-6`, about 0.1 cent with `claude-haiku-5-5`, the model of the other three modes. So the total of 20 USD is reached after about 1,000
shelf photos, long before 5,000 photos; then nobody can use the included key until the next month. A shelf photo counts as one photo in the
allowance, like the others. `RECOGNITION_SHELF_MODEL=claude-haiku-5-5` is the cheap choice: in the trial it missed about 1 product in 20 that was
there, asked back more often and put two marks in the wrong place; Sonnet missed none.

Every household is `unlimited` here unless you say otherwise; [Plans](#plans) has the lines for `free` and `paid`.

**Where the key is:** in `config/included.key` and in the environment of the RecognitionService process, nowhere else. No command prints
it, no log has it, and it is in no backup, as nothing in `config/` is. Only the settings RecognitionService shows to whoever has the admin key say
its last four characters. A new key counts after `restart`. With accounts off it is not used
at all, also with `RECOGNITION_INCLUDED=on`.

**An API key entered earlier with the admin key wins** over the file, for its engine, and its owner pays. `start` warns when there is one.
To remove it:

```
. ~/checkme-stack/config/secrets.env
curl -X DELETE -H @<(echo "X-Admin-Key: $RECOGNITION_ADMIN_KEY") http://127.0.0.1:5482/v1/settings/engines/claude/key
```

## Barcode lookup

InventoryService can ask [Open Food Facts](https://openfoodfacts.org) what a barcode is that no item in the inventory has, so that the app
can fill in the name (its README, "Product data: Open Food Facts"). It is off until `config/stack.env` says so, with or without accounts:

```
PRODUCT_LOOKUP=on
```

Then `scripts/stack.sh restart`. `off` or no line means off; any other word is refused and the running stack is left alone. `status` says
whether the running stack looks barcodes up, and `GET /api/capabilities` of InventoryService says `productLookup: true`.

- **What is sent:** the barcode, and with it, as with any request, the address of this network. Also the product's name and version, and
  the contact below if you set one. Nothing about the household, its lists or its members. An answer, "not found" included, is kept for 7
  days in the inventory that asked, so a barcode is not sent each time.
- **Contact:** Open Food Facts asks API users to say how they can be reached. `PRODUCT_LOOKUP_CONTACT=https://example.org/contact` is sent
  with every lookup. It must be **no personal address**: use a role mailbox or a project page. One word, without spaces or quotes; anything
  else is refused like a wrong `PRODUCT_LOOKUP`. Without the line no contact is sent.
- **Before the app is offered to others**, fill in the usage form of Open Food Facts, linked in their
  [API documentation](https://openfoodfacts.github.io/openfoodfacts-server/api/).
- At most 15 lookups a minute go out for all households together, the limit of Open Food Facts for one address. After that, and when it
  does not answer within 3 seconds, the app asks for the name as without the lookup.

`smoke` asks only whether the lookup is on, which sends nothing. To test the lookup itself without the real service, start the stack with
`ProductLookup__BaseUrl=http://127.0.0.1:<port>/` in the environment and a server of your own there.

## Run a second branded instance

One deployment per brand (PLAN.md D15): a second instance shares nothing with the first. It is the same stack
in its own folder:

- **Own database:** `CHECKME_STACK_DIR` names a new folder, so it gets its own `data/`, `backups/`, `logs/`,
  InventoryService key, and admin key, engine keys and key ring of photo recognition.
- **Own origin:** its own `STACK_PORT` (a different port is a different origin to the browser, so local copies
  stay apart), and its own `CHECKME_PORT`, `INVENTORY_PORT` and `RECOGNITION_PORT`, because the first stack holds the defaults.
- **Own client build:** `build` writes the client into that folder. `CHECKME_CLIENT_DIR` / `CHECKME_CLIENT_REF`
  choose what it is built from and `CHECKME_BRAND` picks the brand folder in it, which gives the client its name,
  icons, colours and features, and both services their name (see Brand).

```
export CHECKME_STACK_DIR=~/brand-stack
mkdir -p "$CHECKME_STACK_DIR/config"
cp deploy/local/stack.env.sample "$CHECKME_STACK_DIR/config/stack.env"
# in that stack.env: CHECKME_BRAND=listly (a folder brand/listly/ in Check-me, name "Listly"), STACK_PORT=8580, CHECKME_PORT=5580, INVENTORY_PORT=5581,
# RECOGNITION_PORT=5582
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

The pictures of list items are copied right after the databases, exactly those the copy of `checkme.db` knows of. One that was deleted in
the seconds between is reported as missing and shows as "no picture" after a restore. Every backup has its own copy of
all pictures; mind the space (up to `CHECKME_MAX_PICTURE_BYTES`, 50 MB, per list and backup).

Backups stay on the same disk as the data: copy `backups/` elsewhere if the node's disk itself must be survivable.

Of the households' inventories those are copied that the copy of `accounts.db` knows of (`without_inventory`: households that
never used it). When one cannot be copied the others still are; the command then fails and deletes no old backups.

The key ring of photo recognition is not in `backups/<time>/` but in `backups-keyring/<time>.tar`, taken right after
the databases. **Copy the two folders to different places:** whoever has both `recognition.db` and the key ring has
the engine keys. Without the key ring only those keys are lost; enter them again. `config/` is not in any backup, so neither is
`config/included.key`: keep that key somewhere safe yourself.

## Restore

`scripts/stack.sh restore ~/checkme-stack/backups/<time>` does these steps; by hand they are the same:

1. Check the backup files: `python3 scripts/sqlite-backup.py check <backup>/checkme.db` (and `inventory.db`,
   `recognition.db`, `accounts.db`, `parties/*.db`) must print `integrity=ok`, and `tar -tf ~/checkme-stack/backups-keyring/<time>.tar` must list
   only `recognition-keys/`. If not, stop: nothing has changed yet.
2. `scripts/stack.sh stop` (if running).
3. Move the current `data/checkme.db`, `data/inventory.db`, `data/recognition/recognition.db` **and their
   `-wal`/`-shm` files** to `data/pre-restore-<time>/`. A stale `-wal` next to a restored file would be replayed into
   it. Move `data/checkme-pictures/` and `data/recognition-keys/` there too. When the backup has an `accounts.db`, also
   `data/accounts.db` with its two files and the whole folder `data/parties/`; the two always go together.
4. Copy the backup files to their places (via a temporary name, then rename), mode 600, and unpack the key ring:
   `tar -C ~/checkme-stack/data -xf <key ring file>`. Copy the pictures with
   `python3 scripts/sqlite-backup.py pictures <backup>/checkme.db <backup>/checkme-pictures ~/checkme-stack/data/checkme-pictures`.
5. `scripts/stack.sh start` (it was running before) and check `scripts/stack.sh status`.

The script finds the key ring by the name of the backup folder. For a backup brought back from elsewhere, put the key
ring in `backups-keyring/<name of the folder>.tar` first. Without that file the present key ring stays; if photo
recognition then says `no_key`, enter the engine keys again. A backup from before CM-086 has no `recognition.db`: the
settings, usage and keys of photo recognition then stay as they are. From a backup without `checkme-pictures/` the
restored list database gets those of its pictures that are still in `data/checkme-pictures/`. A backup from before accounts
has no `accounts.db`: accounts, households and their inventories then stay as they are. One from after brings them all back as they
were, so households deleted, members removed and sessions ended since then are there again, with what was in their lists. After restoring a
backup without `accounts.db`, the contents of lists of households deleted since are in `checkme.db` again, though nobody can open them.

Delete `data/pre-restore-*` once the restored state is confirmed; it holds a database with its key ring. To restore
only one database by hand, do steps 2-5 for that file only (`recognition.db` always with its key ring).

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

## Restore drill with RecognitionService (2026-12-23, on the node)

In a stack of its own (`CHECKME_STACK_DIR` in a temporary folder, ports 8580 and 5580-5582), with a `secrets.env` and a
`stack.env` from before CM-086. Check-me `f0e1eaa`, InventoryService `c69a0b2`, RecognitionService `dd669fb`. The API
keys were made up and no provider was called.

1. Seeded through the gateway: a list, the location `Pantry`, and an engine key ending in `AAAA`;
   `capabilities.recognition` went from `false` to `true`.
2. `scripts/stack.sh backup` with the stack running: three databases with `integrity=ok` (`recognition.db`:
   `engine_keys=1`) and the key ring with one key file.
3. After the backup: engine key replaced by one ending in `BBBB`, a monthly limit of 7 photos, location `Fridge`; then
   the stack stopped, `data/recognition-keys/` deleted, started: `capabilities.recognition` was `false`, the engine had
   no key.
4. With a damaged key ring file, and with an archive of something else in its place, `restore` stopped before changing
   anything. With the right one it restored and started.
5. Result: engine key `AAAA` with its old date, no monthly limit, `capabilities.recognition` `true`, `Pantry` only.
6. Restored again without the key ring file (the present ring stayed, the key still worked) and from a folder without
   `recognition.db` (photo recognition unchanged). A backup with `BACKUP_KEEP=1` deleted the old backup and its key ring.

## Restore drill with pictures (2026-12-26, on the node)

In a stack of its own as above, built from the working tree of CM-103.

1. Seeded through the gateway: an item with a picture. An HTML file sent as `image/jpeg` was refused (`415`).
2. `scripts/stack.sh backup` with the stack running: `pictures=1 missing=0`, the file in `checkme-pictures/` of the
   backup.
3. After the backup the item got another picture: the first answered `404` and its file was gone.
4. `scripts/stack.sh restore`: the item has its first picture again, byte for byte; the second is a `404`, its file is in
   `data/pre-restore-<time>/checkme-pictures/`.
5. Restored again with `checkme-pictures/` taken out of the backup: the picture came from `data/checkme-pictures/`.

## Drill with accounts (2026-12-27, on the node)

In a stack of its own as above, built from the working tree of CM-096, with a `stack.env` from before CM-086. Check-me `b75059b`,
InventoryService `5661a5c`, RecognitionService `a90e6f6`.

1. Accounts off: three items with eight movements (sum 19.75) and a list with two items.
2. `CHECKME_ACCOUNTS=test`, then `first-household Ana "Our home" <link>` while the stack still ran without: backup, `movements
   before: 8, sum 19.75; after: 8, sum 19.75`, all three items shown, list registered. Again: nothing changed. For another
   household or person: refused.
3. Accounts off again: the old inventory was there. One movement more in it, accounts on: the command refused and the household
   kept its stock.
4. Backup, then a movement, a new name for the household and a second household with stock. After `restore` the stock and the
   name were the old ones and the second household and its file were gone. After restoring the backup of step 2, which has no
   `accounts.db`, the household was still there.
5. The same command on a copy of the inventory database of the stack of 2026-12-23, with an older schema: the household's copy was
   upgraded, `inventory.db` was not. With the check or the copy made to fail, `inventory.db` stayed as it was and a
   second run succeeded.
6. A damaged file of one household: the backup had the others, said so and failed.

## Drill with the included key (2026-12-28, on the node)

In a stack of its own as above, with accounts on, built from the working tree of CM-114. Check-me `1d55c53`, InventoryService `181b2e7`,
RecognitionService `3c99070`. The keys were made up, and the engine's `BaseUrl` was a small server on loopback that notes the key it gets: no
provider was called.

1. Off, the default: a new household is told `no_key`; `smoke` OK.
2. On, without the file, with a file others can read, and with two lines in it: `restart` refused each time and the stack kept running.
3. On: a new household recognised a photo without any setup, on the plan `unlimited`, and the server got the key of the file. `smoke` OK.
4. The household set to `free`: after 10 photos in the month nothing was left. With `CHECKME_DEFAULT_PLAN=paid` another had 99 of 100 left.
5. With another key entered with the admin key: `start` warned and the server got that one; after removing it, that of the file again.
6. The key was in no log, database, backup or command line, and in the environment of RecognitionService only; with accounts off not there either.
