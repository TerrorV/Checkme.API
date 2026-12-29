# Verification of CM-122: sent back (2026-12-29)

Code: Check-me `d84ca58` (HEAD of `dev`). One clause does not hold; everything else checked does.

## 1. A barcode on a receipt still decides, when its product was ticked off by barcode before (blocking)

**Task:** "no barcode counts while a photo is being taken or read, and none found on a receipt". The commit and the comment in
`toLines` say the same: on a receipt the numbers "decide nothing".

**What:** after a product was ticked off by barcode, a line of the receipt that carries that barcode is taken for it, whatever
its name is. So in "a barcode and then a receipt", a number that is misread or put on the wrong line has these effects:

- An item still to get, found by its name, starts unticked. Confirming leaves it on the list although it was bought.
- A product that is not on the list loses its name: the line shows the ticked item instead, unticked.

**Where:** `src/photo/photoLines.ts`. `toLines` clears the barcodes in `found` when `kind` is `receipt`, but gives the
untouched `recognition` to `countedBefore`, which compares `recognition.items[].barcode` with the ticked barcodes.

**Reproduce:** in `src/photo/scanCamera.test.tsx`, as in "that the photo of a receipt shows" (`recognize` answers with
`kind: 'receipt'`), but with `await scanMilk()` before the shutter. `milk` has `milkCode`.

| List | Receipt | Expected | Got |
|---|---|---|---|
| milk, bread | bread with `milkCode`, jam | `x bread`, `x jam` | `- bread`, `x jam` |
| milk | jam with `milkCode` | `x jam` | `- milk` |

Without `scanMilk()` the first case gives the expected lines, which is all the existing test covers.

**Required:** the barcodes of a receipt are not used for "already counted" either; names and the answers of the photo still are.
A component test with the barcode ticked off before the receipt. For a cart or a product the barcode must go on counting
("by its barcode" in the same file). If it is meant to count on a receipt after all, the lead has to change the task line.

## Confirmed

- `./scripts/check.sh`: exit 0, 1413 tests. `./scripts/e2e.sh`, whole: exit 0, 122 passed, with `scanCamera.e2e.ts` in the
  three languages at 360 px.
- Tests read against the AC: an unknown barcode as a note that goes away, no barcode while a photo is taken or read or while
  a lookup is running, the typed number, what is missing for a photo, the four combinations of the switches, the hints in en,
  bg and es, and not counting twice by name, barcode and answer.
- In a browser on plain http at 360 px, without an inventory: "Scan" shows the photo buttons and the number field, an unknown
  number is asked about and added as bought, and "Take a photo" leads to the address of the inventory.
- Not tried: a real phone.
