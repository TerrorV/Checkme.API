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
