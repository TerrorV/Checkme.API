# CM-137: sent back by the verifier (2026-12-31)

Checked: Check-me `b39c72f`. Two findings: `check.sh` does not pass here, and a yes to one lower amount lowers others too.
Everything else held (see the end).

## 1. `./scripts/check.sh` exits 1: the first test of `stock.test.tsx` runs out of time in the full suite

- **Where:** `src/business/stock/stock.test.tsx:85`, "show products with cost, price and what is left of it, and materials with
  when they are low". Its `waitFor` has the default second for everything: loading the page the first time, the stock, then the costs.
- **Seen:** it failed in 8 of 8 full runs at `b39c72f` with the default number of workers (2 of `check.sh`, 6 of `BRAND= npx vitest run`):
  "Timed out in waitFor", or the cost still "…". The node has 32 cores and was busy with another project (load 15 to 38).
  Alone the file passes (3 of 3 runs of the folder), and the full suite passes with `--maxWorkers=8` and `=16`. Alone, on the busy node,
  the test took 954 ms.
- **Cause:** time, not the page. With `{ timeout: 10_000 }` on that one `waitFor` the test passed in the one full run I made (change undone).
- **Required:** `check.sh` must exit 0 (AGENTS.md), and the AC asks for component tests. Three agents share this node, so load is normal.
- **Wanted:** the test does not depend on a second being enough, e.g. wait for the page first and give the costs longer, or load the lazy
  page before the tests. Look at the other first waits of the file as well.
- **Not from this task:** `forecastScreen.test.tsx` ("knows what is on the open list") and "shows the brand name and its support link" also
  fail now and then, on the parent `9c88274` too (2 of 3 runs had one of them). With `--maxWorkers=4` one run had one failure each in
  `pictures.test.tsx` and `counter.test.tsx` ("keeps the name of what is in the order"). A longer `asyncUtilTimeout` in
  `src/test/setup.ts` may settle those that only wait too briefly; without that `check.sh` can still fail at random.

## 2. "1 item will have less than now. That is right." also lowers items that the user was never told of

- **Where:** `src/business/stock/bringIn/CheckStep.tsx`, `mayLower`: it stays ticked whatever rows it was ticked for. `BringIn.apply` then sends
  `allowLowerAmounts: true`, which InventoryService takes for every row.
- **Reproduce, the stock changes meanwhile:** Jam 3, Screw 200. Bring in `Name,Amount / Jam,1 / Screw,300`. Tick "1 item will have less than
  now" (Jam). On another device Screw becomes 500. "Bring in 2 rows": Screw is now 300, and the page says "Brought in: 2 items are new or
  changed." Without the tick the same change is refused with "The stock has changed in the meantime, and nothing was written."
- **Reproduce, a row is changed here:** the same file, tick, then "Change" on Screw and enter 30. The box now reads "2 items will have less
  than now. That is right." and is ticked already.
- **Required:** the dry run shown row by row, then applied; and INV-117: "never lowered without saying so".
- **Wanted:** the yes counts only for the rows it was given for. It is taken back when other rows lower an amount. Before writing with
  `allowLowerAmounts`, the rows are looked at once more, and if others lower an amount now, they are shown and nothing is written.
  (The moment between those two calls remains; closing it needs the API.) A test for each of the two cases.

## Not a reason to send it back

- On a phone "Sort by" goes up only: the direction can be turned in the table and not on the cards, so "highest cost first" is not possible.

## What held

- `scripts/e2e.sh stock business counter inventory expiry costs`: 70 passed, with the real gateway and InventoryService. That includes the
  50 materials in Windows-1251 with semicolons and a wrong row, one put right before and one after, staff without prices in any answer, and
  every state at 360 and 1280 px in three languages.
- Read against the AC: the tests for a wrong row, semicolons, Windows-1251 and the keyboard assert what it says. Also there: sorting,
  search, the three filters, the item at the side, several at once, cards on a phone.
- `check.sh` up to the tests: API types, lint and typecheck pass. It stops at the tests, so its build, PWA and brand checks did not run here.
- Looked at in Chromium at 360 and 1280 px through a temporary Playwright script (not the MCP browser): tables, cards, item, columns, check.
