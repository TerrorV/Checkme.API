# CM-136: sent back by the verifier (2026-12-30)

Checked: Check-me `39b3b04`. Two findings, both in what the order shows. Everything else held (see the end).

## 1. A scanned product that the page has not read yet shows as "Item 7" with a total of 0.00 EUR

- **Where:** `src/business/counter/Counter.ts`, `findByBarcode` and `add`; `OrderPanel.tsx`, `itemOf`. `findByBarcode` asks the
  server when no product read so far has the barcode and gets the whole item, but `add` keeps only its ID. Name and price are then
  looked up in the products read earlier, where it is not.
- **Reproduce** (real gateway and InventoryService): open Sell as owner. On another device add "New cake" (5 pcs, selling price
  3 EUR) with barcode 96385074. In Sell, type 96385074 and Enter. The note says "Added: New cake", but the order says
  "Item 7 | Total 0.00 EUR | Without a price: Item 7". It was still so 1.5 s later: nothing reads the stock again until the
  sale is recorded or the page is opened anew. `sell()` also stores the sale with an empty name, which the list of waiting sales
  would show if the connection goes just then.
- **Required:** "search and barcode", and "prices show for owners and members". Someone at the counter is told a wrong total and
  that a product with a price has none, whenever a new product is scanned on a tablet that has Sell open.
- **Why the tests miss it:** in the component test the barcode only the server knows (96385074) belongs to Bread, which the page has read.
- **Wanted:** name, price and unit of the found item are used at once (and its tile appears); a test with an item that was not read before.

## 2. "Back to the order" silently throws away what was typed meanwhile, when the unit differs

- **Where:** `Counter.ts`, `putBack`. It adds up only picks with the same item and the same unit, then removes every pick of that item.
- **Reproduce:** Olives, 200 g in stock, 12 EUR/kg. Tap three times (300 g), "Sold": not enough in stock. Put together the next order:
  Olives, unit kg, 1. Tap "Back to the order" on the first. The order is now Olives 300 g, 3.60 EUR; the 1 kg (12.00 EUR) is gone
  without a word. Expected 1.3 kg, or 1300 g.
- **Required:** the next order is kept when the one before turns out short (the component test of that name, which only has different
  products). As it is, a sale is recorded too small.
- **Wanted:** both amounts are kept, converted to one unit; a test with the same item in two units, and one with the same unit.

## Not a reason to send it back

- "The most sold first" is one visit behind: after three sales in a new business and a reload, Coffee (1 sold) still stood before Muffin
  (3 sold); after a second reload Muffin was first. It follows from `readSold` showing new counts "from the next time on". If the
  counts were awaited briefly when the page opens, the first look would be right.
- `forecast.e2e.ts` "eight weeks of use" failed here too, at about 23:20 UTC. The commit does not touch that feature and its body
  names the hour as the reason; I did not run it on `887b8db` or after midnight.

## What held

- `./scripts/check.sh` exits 0: 2278 tests in 87 files, build, PWA and brand checks.
- `scripts/e2e.sh`, all files: 173 passed, 1 failed (the one above). All 8 tests of `counter.e2e.ts` passed: ten sales by tapping, two
  offline and across a reload, in order; short, recorded anyway, undone; a batch with failed ones; staff get no price in any answer.
- Own checks in Chromium against the real services, with a temporary test file that was removed: the answers of two requests lost after
  the server had recorded the sale, sent again with the same key, three sales counted once and in order; a real wake lock held on
  Sell and released on leaving; a sale short when sent later is recorded and says so; 48 px and axe also on the scanner's dialog,
  "Show everything", the undo dialog of the last sales, and a batch that is short: nothing found.
