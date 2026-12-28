# Verification of CM-108: sent back (2026-12-28)

Code: Check-me `83a8e7a` (HEAD of `dev`). The offline helper does what the task asks. One AC clause did not hold.

## 1. `stores.e2e.ts` did not pass 20 times in a row (blocking)

**AC:** "`stores.e2e.ts` passes 20 times in a row".

**What:** `./scripts/e2e.sh stores.e2e --repeat-each 20` ended with exit 1: 197 passed, 3 failed. None failed in an offline step:

- `stores.e2e.ts:376` (once), "the map is drawn with the mouse and with the keyboard": after "Put on the map: Bakery" the box
  is on the map but never gets the focus (15 s, "inactive").
- `stores.e2e.ts:584` (twice, repeats 12 and 13), "the stores fit a 360 px screen in en": no alert about overlapping
  sections. The page then shows the entrance selected at column 6, row 11 and Dairy and eggs not moved: the `ArrowUp` meant
  for the fifth box went to the entrance.

Traces, until `/tmp` is cleaned: `/tmp/checkme-e2e.ZERxpC/test-results/`.

**Where (from reading the code, not proven):** `src/stores/MapScreen.tsx`, `focusNextRef` and its effect on `[store]`.

- 584: the test clicks "Mark the entrance" and at once presses a key on another box. The entrance takes the focus only when the
  change shows, which can fall between the focus and the key of `press`. The test does not wait for the entrance first.
- 376: the effect clears `focusNextRef` at the next change of `store`, whichever that is. If it is that of an earlier change
  (the new map), the focus goes to the button that is about to disappear, and the box never gets it. A user with a keyboard
  would lose the focus too, so this one may be a fault of the app.

**Is it from this commit?** Not known. These two tests alone, on `83a8e7a` and on its parent `50c1b85`: 80 of 80 passed on each,
and 50 of 50 on each with 32 busy processes. Both now reach the server through the proxy of `offline.ts`, which may shift the
timing; the code above is older (CM-084, CM-107).

**Reproduce:** the command above; it is rare (3 of 200 here), so it can take more than one run.

**Required:** 20 runs of the whole file in a row without a failure. For 584 the test can wait until the entrance has the focus
before the key; that loosens nothing. 376 probably needs a change in the app, which this task excludes: if so, say it on the
board, so that the lead can make a task of it or change the AC. Do not hide it with a retry or a longer timeout.

## Confirmed

- `./scripts/check.sh`: exit 0, 1079 tests.
- `./scripts/e2e.sh`, whole: exit 0, 97 passed.
- `offline.e2e.ts` 10 times: 20 of 20 passed (each first test is 100 reloads in a row). In a copy with `connection.cut()` taken
  out of `setOffline` 10 of 10 failed, so the test does notice a leak, and the second test shows that the proxy alone stops it.
- `stores.e2e.ts:55`, the test the task is about: 20 of 20.
- Every test that loads a page while offline uses the helper. The plain `setOffline` left in `sync`, `scan`, `accounts` and
  `deviceList` (copy) loads no page while offline.
- No app code changed and no expectation loosened; the diff is `e2e/` and `README.md`.
