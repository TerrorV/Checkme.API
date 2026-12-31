# The stack on the test phone

A second place where the whole platform runs, beside the local stack on the Engineering node
([local-stack.md](local-stack.md)): the owner's Galaxy S10+ (SM-G975F, Android 16, 8 GB RAM) with Termux.
Owner 2026-12-23: a cheap host for testing outside the node; agents may deploy to it. It is a test host:
test data only, and it is not production (PLAN.md D9, CM-053 stay as they are).

```
browser on the home network
        |  http://192.168.50.98:8480      (the only port on the network; plain HTTP)
        v
  Checkme.Gateway ---- /                 built client
        |  -------- /api/v2/**, /health  -> Checkme.API         127.0.0.1:5480
        |  -------- /inventory/**        -> InventoryService    127.0.0.1:5481
                                              `-> RecognitionService 127.0.0.1:5482
  everything in ~/checkme-stack on the phone, SQLite files in ~/checkme-stack/data
```

Routes, cache headers and service settings are those of the local stack; the gateway and services are the same
code. What differs is listed under "Differences from the local stack".

## Deploy

From the Checkme.API checkout on the Engineering node:

| Command | What it does |
| --- | --- |
| `scripts/phone-deploy.sh deploy` | Build, copy, stop, back up, start on the phone, check over the network. About 3 minutes. When the backup fails nothing is started: run `start` for the new build without one. |
| `scripts/phone-deploy.sh build` | Export each repo with `git archive` (default `HEAD`), publish the four .NET projects framework-dependent, build the client of `CHECKME_BRAND` (default `home`, which is Restock), into `~/phone-build/app`. |
| `scripts/phone-deploy.sh push` | `rsync` the build to the phone's `~/checkme-stack/app.next` and copy `deploy/phone/phone-stack.sh` there. |
| `scripts/phone-deploy.sh start` / `stop` / `restart` / `status` | Run the phone's script over SSH. `start` takes `app.next` into use; the previous build stays in `app.prev`. |
| `scripts/phone-deploy.sh check` | From the node: `/gateway/health` 200, `/health` 200, `/` 200, `/api/v1/anything` 404, `/inventory/api/Items` 401 (404 with accounts on). Exit 1 when one differs. |

The same variables as `scripts/stack.sh build` choose what is built: `CHECKME_API_REF`, `CHECKME_CLIENT_REF`,
`INVENTORY_REF`, `RECOGNITION_REF`, the matching `*_DIR`, and `CHECKME_BRAND`. Uncommitted work is not deployed.
With the default brand `/health` on the phone answers `Restock API`.
`status` shows the build that runs (`BUILD_INFO`).

The local stack on the node is not touched: other folder (`~/phone-build`), no shared ports.

## Access

- The node reaches the phone as `ssh checkme-phone` (entry in `~/.ssh/config`: `192.168.50.98`, port `8022`, key
  `~/.ssh/id_ed25519_phone`, host key pinned in `~/.ssh/known_hosts`). The key is for this phone only.
- The OpenClaw Gateway has its own key on the phone. Nothing else is authorised.
- The phone is on the owner's home Wi-Fi. "No route to host" means it is off, asleep or has another address:
  ask the owner; do not scan the network. A changed host key is a stop, not something to accept.
- With accounts off: in the app's inventory settings the InventoryService URL is `http://192.168.50.98:8480/inventory`; the key is
  `INVENTORY_API_KEY` in `~/checkme-stack/config/secrets.env` on the phone. The keys, among them the
  gateway's for Checkme.API (`CHECKME_API_KEY`), were generated on the
  phone; do not copy the node's `secrets.env` there or the phone's keys anywhere else.

## Accounts

On since 2026-12-28 (owner: "I want it deployed on 50.98"), by `~/checkme-stack/config/stack.env` on the phone:

```
CHECKME_ACCOUNTS=test
CHECKME_PUBLIC_ORIGIN=http://192.168.50.98:8480
```

Test sign-in: whoever is on the home network can sign in under any name. The app works at that one address only. Lists from before
stay open by their links; `data/inventory.db` (it was empty) is not used. `off` and `restart` go back. See
[local-stack.md](local-stack.md), "Accounts"; there is no `first-household` on the phone.

Staff of a business reach the inventory, without prices, when the InventoryService in the build knows them (INV-116); `start` says when it does
not. Deleting a household or an account also deletes what was in its lists and stores, pictures included.

Every household is on the plan `unlimited`, because this is a test host (owner 2026-12-28). To see what the other plans look like, add one of these
lines to `stack.env` and restart; there is no `plans` command on the phone, so it goes for all households:

```
CHECKME_DEFAULT_PLAN=free
CHECKME_DEFAULT_PLAN=paid
```

## The included key

Off by default. With it all households recognise photos with one key of the owner's, who pays for them; what it means, the allowances and the total
are as in [local-stack.md](local-stack.md), "The included key", with the same lines in `stack.env`. Only the owner decides to switch it on
here, because the key is theirs and whoever is on the home network can make a household. On the phone, in Termux:

```
(umask 077; read -rsp 'API key: ' KEY; printf '%s\n' "$KEY" >~/checkme-stack/config/included.key)
echo RECOGNITION_INCLUDED=on >>~/checkme-stack/config/stack.env
~/checkme-stack/phone-stack.sh restart
```

A photo of a shelf goes to a better model than the others, `RECOGNITION_SHELF_MODEL` (default `claude-sonnet-5-6`): about 2 US cents a photo instead of
about 0.1. The total for all households, 20 USD a month unless `stack.env` says otherwise, is reached after about 1,000 shelf photos.

The build must be from after REC-011. When the file is missing, can be read by others or holds more than one word, or when `RECOGNITION_SHELF_MODEL` is not one of the
engine's `Models` in `config/recognition.json`, `restart` says so and leaves the stack running;
`deploy` has stopped it by then. The key is not printed or logged, only RecognitionService gets it, and the backups leave the file out.
An API key entered earlier with the admin key wins over the file; `start` warns.

## Barcode lookup

Off by default. With it InventoryService asks Open Food Facts what a barcode is that no item has. The owner said yes to it for this phone
(2026-12-29). In Termux:

```
echo PRODUCT_LOOKUP=on >>~/checkme-stack/config/stack.env
~/checkme-stack/phone-stack.sh restart
```

`status` then says `barcode lookup in Open Food Facts: on`. Any other word than `on` or `off` is refused by `restart`, which leaves the stack
running; `deploy` has stopped it by then. `off` and `restart` end it.

Open Food Facts gets the barcode and, as with any request, the address of the home network, also the app's name and version; nothing about
the household. `PRODUCT_LOOKUP_CONTACT=...` adds a way to reach whoever runs this: a role mailbox or a project page, **no personal address**,
one word without spaces or quotes. Before the app is offered to others, the usage form of Open Food Facts must be filled in. More in
[local-stack.md](local-stack.md), "Barcode lookup".

## Differences from the local stack

| | Local stack (node) | Phone |
| --- | --- | --- |
| Publish | self-contained `linux-x64` | framework-dependent, no runtime identifier; run as `dotnet X.dll` |
| Runtime | in the build | Termux packages `aspnetcore-runtime-10.0` (10.0.16) |
| SQLite | bundled `e_sqlite3` | Termux's `libsqlite`, linked as `libe_sqlite3.so` into each service folder by `phone-stack.sh start` |
| Script | `scripts/stack.sh` | `deploy/phone/phone-stack.sh` (on the phone), driven by `scripts/phone-deploy.sh` |
| Backup, restore, smoke | yes | backup only (below) |
| Foreign keys in SQLite | on in the bundled library | off in Termux's: `phone-stack.sh` passes `Foreign Keys=True`, InventoryService sets it for the households' files. A new database needs the same |
| Start after a reboot | manual | manual |

Why the SQLite link: Termux's .NET reports the platform `linux-bionic-arm64`. No NuGet package ships a native
library for it, and the ones for `linux-arm64` and `linux-musl-arm64` do not load on Android: the service aborts
at its first database call. The same will be true of any other package with native code; check for one when a
service gains a dependency (`find <publish folder> -name '*.so'`).

## Limits

- **Plain HTTP on a network address**, so browsers refuse the camera (scanner, photo) and the service worker
  (install, offline start) there, exactly as on `http://openclaw-engineering:8480`. They need the public HTTPS
  address (Cloudflare Tunnel; owner has not yet chosen the domain or issued a token).
- **Android may stop the processes.** `phone-stack.sh start` takes a Termux wake lock; battery optimisation and
  the phantom-process limit are unchanged. If `status` shows services stopped, start again and tell the owner.
- **Backups** are made with the stack stopped, by every `deploy` and by `backup`: one tar of `data/` and `config/` in `~/checkme-stack/backups`
  on the phone, newest 5 kept. It holds the keys in `config/secrets.env` and the key ring, so keep it private; `config/included.key` is left out, so put that key
  back by hand after a loss. No restore command: stop, put `data/` back, start.
- **Photo recognition** works for a household once its owner has entered a key in the app, or for all with the included key; the photo comes from the phone's camera app, which plain HTTP allows.
- The address `192.168.50.98` is not reserved on the router as far as is known; it can change.

## Rules for agents

- Deploying to the phone is allowed without asking; it is the only place besides the node's local stack where
  that holds. Pushing, merging to `main`, production and anything public stay owner-approved (PLAN.md D12).
- Do not expose the phone to the internet (tunnel, port forward) without the owner's go-ahead.
- Leave the rest of the phone alone: it runs its own `openclaw-gateway` service and the owner's Termux setup.
  No `pkg upgrade`, no removal of packages, no changes outside `~/checkme-stack`.
- Run `scripts/phone-deploy.sh check` after every deploy and report its output; a deploy without it is not done.

## Setting the phone up again

Done once on 2026-12-23; needed again only after Termux is reinstalled.

1. In Termux: `pkg install openssh termux-services rsync aspnetcore-runtime-10.0 libsqlite curl`, start `sshd`
   (port 8022).
2. Add the node's public key (`~/.ssh/id_ed25519_phone.pub`) to the phone's `~/.ssh/authorized_keys`; the owner
   or the Gateway does this. Then pin the phone's host key on the node, after the owner confirms its fingerprint.
3. `scripts/phone-deploy.sh deploy`. The first start creates `config/secrets.env`, `config/recognition.json`
   and the databases.

Installing `aspnetcore-runtime-10.0` on 2026-12-23 also moved the phone's `openssl` from 3.6 to 4.1; the
`openssl3` package keeps the old libraries for programs such as `sshd`. Termux mirrors slowed to about
70 kB/s after the first megabytes of a file from this network: if a large package crawls, fetch it elsewhere in
ranges of about 12 MB, check it against `apt-get install --print-uris`, and put it in
`/data/data/com.termux/cache/apt/archives` before running `apt-get install`.

## When something is wrong

| Symptom | Cause and fix |
| --- | --- |
| A service aborts right after start, log ends without an exception | SQLite library not linked: `phone-stack.sh start` does it; do not start a service by hand without the link. |
| `start` says "port N already answers" | A service from an earlier start is still running without a pid file: `phone-stack.sh stop` stops those too. |
| `check` fails from the node but `status` is fine on the phone | The phone's address changed or the Wi-Fi dropped: ask the owner. |
| `ssh checkme-phone` asks for a password or is refused | The node's key is no longer in the phone's `authorized_keys`: ask the owner. |
