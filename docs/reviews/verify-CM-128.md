# Verification of CM-128: sent back (2026-12-30)

Code: Check-me `741760b` (HEAD of `dev`). `check.sh` is red in half of the runs, because of code this task added. Everything
else checked holds.

## 1. Counting unsent changes fails once the receipts database is closed; `check.sh` fails with it (blocking)

**What:** `./scripts/check.sh` exited 1 in 2 of 4 full runs on a clean checkout. All 1885 tests pass, but Vitest reports
unhandled rejections and stops the script before the build. Seen in `src/account/household.test.tsx` (twice in one run, last
tests "is not possible for the only member" and "is not possible for the only owner") and in `src/account/account.test.tsx`
("is possible for an owner next to another owner"):

```
InvalidStateError: An operation was called on an object on which it is not allowed ...
  IndexedReceiptsDb.all    src/receipts/receiptsDb.ts:37
  ReceiptOutbox.unsent     src/receipts/ReceiptOutbox.ts:111
  Object.unsent            src/account/deviceData.ts:80
  AccountSession.unsent    src/account/AccountSession.ts:649
  show                     src/account/useUnsent.ts:10
```

**Where:** `DeviceData.unsent()` could not reject before: the lists and stores count in memory, and `countUnsent` has a
`.catch(() => 0)`. Now it also awaits `receipts.unsent()`, which opens a transaction on a database that `abandon()` may have
closed. `useUnsent` counts, sends, and counts again, without a catch; when the data is closed in between (page closed, another
account, signed out in another tab), the second count rejects.

The line added to `household.test.tsx` in this task ("under load it ended with an unhandled error once") changes one test and
does not touch this path.

**Reproduce every time** (fails on `741760b`, passes on its parent `9a06fac`):

```ts
import { expect, it } from 'vitest';
import { openDeviceData } from '../account/deviceData';
it('counts after it was closed', async () => {
  const data = openDeviceData('', 'ana', async () => new Response('{}', { status: 503 }));
  expect(await data.unsent()).toBe(0);
  data.close();
  await new Promise((r) => setTimeout(r, 100));
  expect(await data.unsent()).toBe(0);
});
```

Running only `src/account` did not show it in 6 runs; the full suite on a busy machine (load 30 to 40) does.

**Required:** AGENTS.md: `check.sh` must exit 0. Counting must not reject after the data was closed, with a test like the one
above. A failure to read the receipts while the data is open must not silently become "nothing unsent" if that can be avoided:
the warning before signing out depends on the count. Fix it in the code, not by waiting in more tests, and run `check.sh`
several times. Look at the other calls that can reach the closed database too (`undo`, `forget`, `sync`).

## Checked and fine

- `scripts/e2e.sh` with the real services: OK, 142 tests, `receipt.e2e.ts` among them (one price put right, confirmed twice, two
  answers lost, three requests with one key, one receipt, undone, "You saved this one today.").
- Read the component tests for each case in en, bg and es, and those for wrong and foreign QR codes: they assert what the AC says.
- 360 px: looked at the pictures of the sheet (en), of wrong values (bg) and of the saved line (es): nothing cut off.
- In a browser through the playwright MCP at 360 px against the real services: confirmed offline, "waits on this device", sent
  when online (1 receipt), undone (0 receipts); "Do not keep the prices" remembered over a reload; "1 change has not been sent
  yet and will be lost." before signing out; afterwards no database or setting of the account is left.
- Amounts, names, units and the replay with the same key fit what InventoryService accepts.
- The choices named in the commit message are acceptable, also the fake provider instead of the built-in fake engine.
- `api/inventory-swagger.json` is older than InventoryService's (INV-112): only a warning, for CM-129.
