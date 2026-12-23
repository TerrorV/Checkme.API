# CM-084: sent back by the verifier (2026-12-23)

Code: Check-me `a9bf3e1`. The map editor itself met every clause I tried (list at the end). One finding: its new component test
makes `scripts/check.sh` fail, which must exit 0.

## Finding

### 1. `check.sh` fails on the first test of `map.test.tsx` (must fix)

- **Where:** `src/stores/map.test.tsx:63`, "the map itself > is made from the store's screen with a chosen size":
  `await screen.findByRole('link', { name: 'Store map' })`.
- **Seen:** `Unable to find role="link" and name "Store map"`; the page still shows the "Opening stores" spinner. The test ends after 1.1 to 1.2 s.
- **Reproduce:** `./scripts/check.sh` in Check-me. The node (32 cores) had a load average of about 35 to 55 from other work throughout.

  | Run | `a9bf3e1` | parent `f0e1eaa` |
  |---|---|---|
  | `scripts/check.sh` in the checkout | failed 4 of 4 | not run |
  | `npm ci`, then `npm test`, in a scratch clone | failed 2 of 3 | passed 3 of 3 |
  | `npm test` again without `npm ci` | passed 5 of 5 | not run |

  `map.test.tsx` alone passed right after `npm ci` too (one run), so a green `npm test` does not show that this is fixed.
- **Cause:** `App` loads `StoresSection` with `lazy(() => import(...))`. The first test of the file also pays for transforming and importing
  that module, and after `npm ci`, with the whole suite running, this takes longer than the 1000 ms that `findBy*` waits.
  Checked in the scratch clone: with `await import('./StoresSection');` at the top level of `map.test.tsx`, `npm ci` and `npm test` passed 4 of 4.
- **Required:** `scripts/check.sh` exits 0, several times in a row, also on a busy node. Loading the module before the tests is one way. Other test
  files that open the stores through `App` (`stores.test.tsx`, `shopping.test.tsx`, `features.test.tsx`) did not fail here, but may
  depend on the same time limit; please look at them.

## Checked and fine

- `scripts/check.sh`: install, API types, lint and typecheck pass; it stops at the test above, so its build, PWA and brand steps did not run here.
- `scripts/e2e.sh`, default brand: 23 of 23 passed, with the map tests by finger, mouse and keyboard and the 360 px layout in en, bg and es.
  The domako and sample brands were not run.
- Read the component tests: they cover size, placing, moving, resizing, entrance, overlap warning, sections not on the map, removal,
  offline with a reload, `out_of_bounds` for a box and for the map, `no_map`, and bg and es. `applyStoreChange` agrees with `stores-v2.md` rule 7.
- Tried in Chromium, 360x740 with emulated touch, against the real API: 6x6 and 10x12 maps, placing by tap, dragging and resizing with a finger,
  arrow keys up to the edge, overlap warning, entrance, a smaller size refused with the name of what is outside, a move made offline and sent
  after reconnecting, removing the map. No page errors, no sideways scrolling.
- The commit body has the browser findings. No secrets, database files or build output in the commit.
