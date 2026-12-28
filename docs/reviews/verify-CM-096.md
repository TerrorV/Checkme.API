# Verification of CM-096, second round: sent back (2026-12-28)

Code: Checkme.API `00d43a2`, Check-me `3f0b965` (HEAD of `dev`), InventoryService `5661a5c`, RecognitionService `a90e6f6`.
Finding 1 of the first round (below) is fixed. One new finding blocks. Stack of its own, ports 8580 and 5580-5582.

## 3. The smoke test with accounts on fails every time with the current Check-me (blocking)

**AC:** "smoke test in both settings".

**What:** with `CHECKME_ACCOUNTS=test`, `scripts/stack.sh smoke` ends with exit 1. These two failed in three runs of three:

- `e2e/pictures.e2e.ts:46`, "a picture taken offline shows in a second browser ...": the second browser never gets `milk`.
- `e2e/pictures.e2e.ts:113`, "a picture full of detail ...": no `PUT` is ever sent.

Run 3 used a clean export of `3f0b965` for the tests: 2 failed, 38 passed. (Runs 1 and 2 also had three failures in
`reload.e2e.ts`, an uncommitted file of CM-107 newer than the build; those do not count.)

**Where:** `cmd_smoke` in `scripts/stack.sh` chooses whole files by `grep accountPages`. `pictures.e2e.ts` (CM-104) has both
kinds of test: these two open `/` without signing in and expect a list on the server, while others in the file sign in. In
Check-me's `scripts/e2e.sh` they use the origin without accounts. In `smoke` both origins are the one with accounts, where the
list of somebody not signed in stays on the device. With accounts off the whole file is left out, so these two run in neither
setting that suits them. Run by hand against this stack with accounts off, both pass.

The commit body of `00d43a2` names Check-me `74c0087`, which does not have the file; `3f0b965` was committed before it.

**Reproduce:** `stack.sh up` from the current `dev` of all repos, `CHECKME_ACCOUNTS=test`, `restart`, `smoke`.

**Required:** `smoke` passes in both settings with the current Check-me `dev`, and each test runs in the setting it is meant for,
also when a file has both kinds. If that needs a change in Check-me (splitting the file, or a tag), say so on the board.

## Confirmed in the second round

- `./scripts/check.sh`: exit 0, 771 tests.
- Accounts off, default `stack.env`: four runs in a row, 48 passed each, no 429. With `CHECKME_RATE_LIMIT=60`: 48 passed.
- The limit still holds for others: 320 calls each from 127.0.0.1 and the network address during a smoke run gave 300
  answers and 20 times 429. That run failed only at `language.e2e.ts:10` (CM-107).
- No helper process or pid file is left after a run, also after a failed one.
- `first-household` twice (second time nothing changed; the inventory was empty this time), `backup` and `restore`: exit 0.
- The two tests of finding 3 with accounts off, run directly: 2 passed.
- Not repeated: the gate of M14 in a browser, and the move with real stock (first round; that code has not changed).

The commit body's second race, `stores.e2e.ts:511`, did not show up here. The lead should see that CM-107 covers it.

---

# Verification of CM-096: sent back (2026-12-27)

Code: Checkme.API `124454c`. One finding blocks; everything else in the task was confirmed.

## 1. The smoke test with accounts off does not pass with the default settings (blocking)

**AC:** "smoke test in both settings".

**What:** `scripts/stack.sh smoke` with `CHECKME_ACCOUNTS=off` ends with exit 1. The tests at the end of the run,
`e2e/sync.e2e.ts:45` and/or `e2e/scan.e2e.ts:55`, get `429` from Checkme.API. The tests in `stores.e2e.ts` just before
them use up `CHECKME_RATE_LIMIT=300` per minute, the default in `stack.env.sample` (also the value in
`~/checkme-stack/config/stack.env`); all tests count as one client, 127.0.0.1.

**Where:** `cmd_smoke` in `scripts/stack.sh`. With accounts on it already raises the sign-in limit of its second gateway
(`100000`), but nothing deals with Checkme.API's limit. Check-me's `scripts/e2e.sh` starts its API with
`RateLimiting__PermitLimit=100000`, so the problem does not show there.

**Reproduce:** a stack of its own (`CHECKME_STACK_DIR` in a temporary folder, ports 8580, 5580-5582), `stack.sh up`, accounts
off, then `stack.sh smoke`. Runs with the default limit:

| Check-me | Result |
| --- | --- |
| `74c0087` | 2 failed (429), 46 passed |
| `74c0087` | 2 failed (429), 46 passed |
| `b75059b` | 1 failed (`language.e2e.ts`, see 2), 47 passed; this run was slower (2.6 min instead of 1.9) |
| `b75059b` | 2 failed (429), 46 passed |
| `b75059b` | 2 failed (429), 46 passed |
| `b75059b` | 1 failed (429), 47 passed |

None of the six passed. (A seventh was discarded: Check-me's `node_modules` was being reinstalled during it.) With
`CHECKME_RATE_LIMIT=100000` in the environment and a restart, all 48 passed. It depends on speed: a slower run stays below
the limit, which may be why the run in the commit body passed. Whether it was already so before CM-096 was not checked.

**Required:** the documented command passes repeatedly with the default `stack.env`, without weakening the limit of the
running stack for others. Please run it at least three times in a row and give the results.

## 2. `language.e2e.ts:10` fails now and then (not blocking for CM-096)

"the language is switched offline, and kept over a reload": the item added right before the reload is gone. The commit body
reports it; seen here once in seven full runs. If it is the race suspected there, an item can be lost on a real device
too, so the lead should give it a Client task. It can also make a run for finding 1 fail; report that separately.

## Confirmed, no change needed

- `./scripts/check.sh`: exit 0, 771 tests.
- Smoke with accounts on, default settings: 25 passed, twice; the second gateway is gone afterwards.
- No line for `CHECKME_ACCOUNTS`: the stack runs without accounts; `first-household` is refused.
- `first-household`: backup first; 5 movements, sum 16 before and after; list registered; again: nothing changed;
  another household or owner: refused; `inventory.db` changed since: refused, the household keeps its stock.
- `backup`/`restore`: stock and household name came back and a household made after the backup was gone; restoring a backup
  without `accounts.db` left the accounts alone. Accounts off again: the old inventory was there.
- Gate of M14 in Chromium at `http://openclaw-engineering:8580` (Check-me `b75059b`): Ana and Boris (by invitation) see the
  same list and stock; Carol gets 404 for the list, the stock and the household; a guest opens the event list from the decoded
  QR code without signing in, adds an item, gets 401 for the household's list and stock, and is told when the list ends. No
  page errors, no 5xx.
- Not repeated: an older schema, and the check or the copy made to fail.
