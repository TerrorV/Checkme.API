# Verification of CM-124: sent back (2026-12-30)

Code: Check-me `0c1de2e` (HEAD of `dev`). Finding 1 blocks; finding 2 is small and goes along. Everything else checked holds.

## 1. A name that is typed but not picked is dropped, and "Saved the recipe" is said all the same (blocking)

**Task:** change a recipe; "a missing item can be added on the spot".

**What:** when a name is typed in an item field and Save is pressed without a tap on "Add "..." as a new item", the text is
thrown away without a word and the recipe is saved without it. Later sales and batches then take the wrong things out of stock.
A name that is already in the inventory does count when typed in full, so the same gesture works for one item and not for another.

Reproduced with the built client, the real gateway and InventoryService, recipe "Bread" with Flour 500 g:

| Typed, then Save at once | Expected | Got |
|---|---|---|
| "Spelt flour" over "Flour" in the line | the new item, or the field says that one must be picked | "Saved the recipe "Bread"."; still Flour 500 g |
| "Add another item", "Yeast" in line 2 | the same | "Saved the recipe "Bread"."; no second line |
| "Loaf" under "What it makes" | the same | saved; it makes nothing |
| "Yeast" in line 2, then Cancel | "Save the changes?" | closes without asking |

**Where:** `src/inventory/ItemAmountFields.tsx`, `leave()`: text that is no known item goes on blur, and the dialog never hears
of it. `usedLines` in `recipeDraft.ts` then skips the line without an item, and `contentOf` sees no change.

**Required:** typed text is never lost silently. Either it counts as the new item (its missing quantity and unit are then asked
for as usual), or it stays in the field and Save stops there with a message. Cancel, Escape and Back ask first. Component tests
for a typed name over an existing item, in a new line and as the product, each followed directly by Save, and one by Cancel.

## 2. "The recipe "Theirs" already makes ." without the item's name (small)

**What:** the product is typed as a new item ("Bun"); meanwhile somebody else adds Bun and a recipe "Theirs" that makes it.
Save says: "The recipe "Theirs" already makes . Change that one, or pick another item here."

**Where:** `RecipeDialog.tsx`, `explain`: `pickedName(sent.product.item, items)` uses the `items` from before `addItems` read
them again, so the ID is not found.

**Reproduce:** component test with `FakeInventoryApi`: pick the new item "Bun" as the product, then before Save add
`stockItem(9, 'Bun')` to `api.items` and a recipe that makes item 9 to `api.recipes`.

**Required:** the message names the item.

## Confirmed

- `./scripts/check.sh`: exit 0, 1469 tests. `./scripts/e2e.sh`, whole: exit 0, 126 passed.
- `api/inventory-swagger.json` is that of InventoryService `54ce383`; the warning about a newer one is as the commit says.
- Component tests read against the AC: they run in en, bg and es and cover both 409s, 422, 400 (item gone, other), 404 and no
  answer; names, descriptions and focus of the fields.
- e2e read: the muffin from flour and eggs, and the printed part of 45 g filament and one magnet with the keyboard alone, both
  compared with what InventoryService stored.
- In a browser with the real services: without a household `#/inventory/recipes` offers no recipes; an item deleted elsewhere
  is said at its field, which gets the focus; a recipe deleted elsewhere is added again; focus returns to the row on closing.
- Pictures at 360 px: the item, the recipes, the dialog, all errors, a refusal and the unsaved question, each in at least one
  of the three languages; nothing is cut off or overlaps. The measuring e2e passes in all three.
- The choices listed in the commit are acceptable, and so is the change to `accounts.e2e.ts`.
