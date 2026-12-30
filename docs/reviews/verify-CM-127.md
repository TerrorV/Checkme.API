# Verification of CM-127: sent back (2026-12-30)

Code: Check-me `5c362dd` (HEAD of `dev`). The sentence of a chart can say the opposite of the chart below it. Everything else
checked holds.

## 1. "Nothing last week" or "About the same" above a chart that shows otherwise (blocking)

**What:** the AC wants "one plain sentence with the main change". For sales and batches only the lines in the unit of the most
regular one are compared; for food groups only the sorted products. When those did not change, the sentence still speaks for the
whole chart, and is false. A bakery that sells by the piece and by the kilogram gets there easily.

Reproduced in a browser with the built client at 360 px (answers of InventoryService made up), and in a component test with
`FakeTrends`. Six weeks, the last one is the current week:

| Chart | Data | Sentence | True |
|---|---|---|---|
| Sold | Latte 5, 5, 5, 0, 0, 0 pcs; Bread 0, 0, 0, 0, 9, 0 kg | "Nothing last week, and nothing the week before." | 9 kg of bread last week, none before |
| Sold | Latte 5, 5, 5, 5, 5, 0 pcs; Bread 0, 0, 0, 1, 30, 0 kg | "About the same last week as the week before." | bread 30 kg instead of 1 kg |
| Batches | Muffin 5, 5, 5, 0, 0, 0 pcs; Dough 0, 0, 0, 0, 9, 0 kg, 4 kg of it failed last week | "Nothing last week, and nothing the week before." | 9 kg made and 4 kg failed last week |
| Food groups | Fruit in weeks 2 and 3 only; 3 products not sorted yet last week | "Nothing last week, and nothing the week before." | 3 products last week, not sorted yet |

In each case the values shown right under the sentence (last week is chosen at first) contradict it.

**Where:** `src/inventory/InsightsScreen.tsx`: `Sales` and `Batches` call `mainChange(inUnitOfFirst(...))`, `FoodGroups` calls
`mainChange(sorted)`; `describeNoChange` then words `same` and `none` without naming what was compared.

**Required:** "Nothing ..." only when no row of the chart has anything in the two periods, "About the same ..." only when no row
changed; a row that did change must be able to give the sentence. How amounts in different units are ranked is up to the
developer (for example the next unit when the first has no change). Component tests in the three languages for each row of the
table. The rule about units in `trends.test.ts` alone does not show this.

## Not blocking

- `g` and `kg` (and `ml` and `l`) count as different units: Beans 100 to 110 g is named as the main change while Bread went from
  1 to 30 kg. These can be compared; worth doing with finding 1.
- The layout test is called "light and dark", but the default brand has no dark colours, so a default `e2e.sh` measures light
  twice. Only `BRAND=domako` shows the dark page.

## Confirmed

- `./scripts/check.sh`: exit 0, 1721 tests. `./scripts/e2e.sh`, whole: exit 0, 138 passed, none skipped.
- Start bundle, both commits built here: index 724149 -> 724087 bytes, languages 38 to 48 bytes more, so 14 to 24 bytes less
  together (gzipped 26 to 31 bytes more). The page and its texts are chunks of their own.
- Component tests read against the AC: the sentence, too little data with its date, the table, in en, bg and es; food groups only
  where switched on; sales from `products`, not `items`; sales and batches only where there are any; "about 1.5 kg a week".
- e2e read: real InventoryService; the charts use answers moved to last week, as the commit says.
- 360 px: the layout test passes in the three languages, with the default brand and with `BRAND=domako`. Four of its pictures
  (bg, es and en light; en dark) and one page of my own looked at: nothing cut off, no sideways scrolling.
- Dark: bars have a contrast of at least 4.1:1 in the light and 5.4:1 in the dark; what failed is also striped. The effect for
  colour-blind people was not simulated.
- The span of 12 months stays under the limit of 104 weeks of `/insights/basket`.
- The other choices listed in the commit are acceptable.
