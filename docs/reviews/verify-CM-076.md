# CM-076: sent back by the verifier (2026-12-22)

Code: Check-me `1432163`. One acceptance criterion is not met: "no clipped text at 360 px width in any language, looked at in a browser".
Everything else passed (list at the end), so only the layout below needs work.

## Findings

### 1. The "Undo" button covers the names of ticked-off products (must fix)

- **Where:** `src/scan/ScanToTick.tsx`, the list of scanned items: `ListItem` with `secondaryAction`. MUI reserves 48 px for the
  action, the size of an icon button; the text button is wider, so the name runs under it.
- **Reproduce:** home brand build (`BRAND=domako`), 360 px wide viewport, language `bg` or `es`. Open the scanner, type `4006381333931`, name the
  product "Кафе на зърна" / "Leche desnatada", press "Добави като купен" / "Añadir como comprado". Look at the line in the scanner dialog.
- **Seen:** the end of the name and the button text are printed over each other and neither can be read.
  Right edge of the name against left edge of the button's text, in px, with Roboto (the theme's font) loaded:

  | Line | Name ends | Button text starts |
  |---|---|---|
  | bg `Отметнато: Кафе на зърна` / `Отмени` | 250 | 228 |
  | bg `Отметнато: Прясно мляко` / `Отмени` | 247 | 228 |
  | es `Tachado: Leche desnatada` / `Deshacer` | 243 | 216 |
  | es `Tachado: Café en grano` / `Deshacer` | 222 | 216 |
  | en `Ticked off Wholemeal bread` / `Undo` | 247 | 238 |

  It also happens with this node's fallback font (DejaVu Sans). English had a milder form of it before this task; the longer words make it the usual case.
- **Required:** the name wraps before the button in all three languages, also for long names.

### 2. The Spanish "no camera" message is cut off with a wide font (must fix)

- **Where:** `src/scan/CameraView.tsx`, the `Alert` with its action button; text `scan.problem.missing` in `es`.
- **Reproduce:** 360 px, `es`, `getUserMedia` rejecting with `NotFoundError`, on this node (DejaVu Sans, as Roboto is not bundled). Open the scanner.
- **Seen:** "encontrado" loses its last letter: the message is 79 px wide and needs 81 px. With Roboto it fits (84 px), but the
  text column is that narrow because "Reintentar" stands beside it, so the longer Spanish messages run to a dozen or so lines.
- **Required:** no cut-off text with either font, e.g. with the button below the message on narrow screens.

### 3. The last digit of a 13-digit barcode is hidden in Bulgarian with a wide font (same cause, please check)

- **Where:** `src/scan/ScannerDialog.tsx`, number field beside the button "Въведи".
- **Seen:** at 360 px with DejaVu Sans the field shows 116 px of the 134 px the number needs, just when the user is told to look for a wrong
  digit. It fits with Roboto, and in `en` and `es` with both fonts.

The existing browser check reported no overlap; please look at the scanned lines with a few names of 12 to 25 characters this time.

## Passed

- `./scripts/check.sh` exit 0 (default, domako and sample builds); `npm run e2e` for the default brand (5 passed) and the sample brand (4 passed, scan skipped as its feature is off).
- In a scratch copy: a key removed from `core` or `scan` in `bg` or `es`, or from English, is a type error; a misspelt or missing placeholder fails
  `catalogues.test.ts`; hard-coded JSX text in `src/screens` and `src/scan` fails lint; scan texts forced into the sample build fail `check-brand.mjs`.
- Component tests in `bg` and `es` cover plurals, the order of the language choice, comma and dot, and the units sent.
- The commit body has the comparison of options. Languages are chunks of their own, precached; switching offline works (e2e).
- Browser at 360 px, home brand, light, 22 screens and states per language, looked at: nothing else clipped or overlapping.
