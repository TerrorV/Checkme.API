# Verification of CM-125: sent back (2026-12-30)

Code: Check-me `673eb0c` (HEAD of `dev`). Findings 1 and 2 break "a lost connection never counts twice (`Idempotency-Key`)".
Everything else checked holds.

## 1. A correction of the stock counts twice after a lost answer (blocking)

**What:** a batch is short, "Correct the stock of Flour" is opened, and the correction is written but its answer is lost. The
next Save adds the difference to the old amount once more. The stock is then wrong, and nothing says so.

Reproduced with the built client, the real gateway and InventoryService. Flour is 0.2 kg; the count is 2; the POST arrives, its
answer does not (stock is now 2 kg):

| Then | Expected | Got |
|---|---|---|
| Cancel while still offline; online again; "Correct the stock of Flour", 2, Save | 2 kg | 3.8 kg |
| In the same dialog: 3 in place of 2, Save | 3 kg | 4.8 kg |

**Where:** `src/inventory/CountDialog.tsx`, `save()`: the difference is taken from `item.amount` as it was read before the lost
answer, and the key is new when the number is another one or the dialog was opened again (`attempt` is lost with it).
`BatchDialog.tsx`, `onClose` of `CountDialog`: when reading the stock fails, the old amount stays and can be corrected again.
In the first case the dialog still says "The inventory says 0.2 kg."

**Required:** after a correction without an answer (status 0 or 5xx), no other one is sent until that one is settled: by the
same request with the same key, or by reading the stock again successfully and counting from that. This also holds after the
dialog was closed and opened again. Component tests for both rows of the table; the existing test only covers the same number
again in the same dialog, with a request that never arrived.

## 2. A sale or batch counts twice when "Try again" is refused before it reaches the service (blocking)

**What:** the answer to a sale is lost, "Try again" is answered 401 (session over). The dialog forgets that the first one may
have been recorded: the form opens, "Record the sale" is back, and it sends a new key.

Reproduced with the real services: Muffin 17, one sold, answer lost after the service wrote it; cookies removed; Try again: "You
are no longer signed in. Sign in again first."; cookies put back in the same page (as signing in from another tab does); Record
the sale: Muffin 15 and two sales. Closing at that point also no longer points to the last sales. In a component test the same
happens with 401, 404 and 429 (`loseNext` for `createSale`, then `failNext`). Batches use the same code; not tried separately.

**Where:** `src/inventory/useRecording.ts`: `start` clears `unanswered`, and `again` sets it only for status 0 and 5xx.
`SaleDialog.record` and `BatchDialog.submit` then make a new key.

**Required:** once an answer was lost, only an answer from InventoryService about this request settles it (recorded, or refused
by the service itself, such as 409 `insufficient-stock`). A 401, 403, 404 of the gateway, 408 or 429 does not: the reason is
shown, the form stays shut, and Try again keeps the key. Component test for a sale and a batch.

## Confirmed

- `./scripts/check.sh`: exit 0. `./scripts/e2e.sh`, whole: exit 0, 130 passed. The swagger warning is as the commit says.
- Component tests read against the AC: in en, bg and es; plus, minus and typed numbers, a double tap, short sale and batch,
  failed ones, changed amounts, expiry date, undo, the list. A plain member records and undoes, and the list says who.
- e2e read: a batch of 20, 3 sold from stock, 2 made to order, a short sale recorded anyway, undo; amounts compared with what
  InventoryService stored, and a lost answer followed by a plain Try again counts once.
- The layout e2e passes at 360 px in the three languages; four of its pictures looked at (short batch bg, short sale es, sale
  done es, list en): nothing cut off or overlapping.
- The choices listed in the commit are acceptable.
