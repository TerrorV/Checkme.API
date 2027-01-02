# Checkme plan (Checkme.API + Check-me client)

Revision 2 (2026-12-12). **Set by the boss agent; the owner put all design choices on the table.** Revision 1 (same day, repair-then-extend) is replaced.
Work queue: [BACKLOG.md](BACKLOG.md). Contract: [api-v2.md](api-v2.md). Sister plan: `/home/openclaw/workspaces/InventoryService/docs/PLAN.md`.

## Goal

Relaunch Checkme as a small, dependable shared checklist and the household's front door:

1. Nothing a user types is lost - offline, on a bad connection, or when two people edit at once.
2. The service is safe to leave on the public internet.
3. InventoryService can read purchases and add items through a stable contract.
4. The same web app shows the inventory screens (intake, stock, deductions, reorder).

Since 2026-12-26 the direction is wider (D21, owner-questions Q-10): one inventory platform for individuals and small businesses, with the checklist as one view of it and as a plain offline checklist without an account.

Out of scope: native apps, attachments other than an item's picture (D24).

## Where the project stands (verified 2026-12-12 by reading the code; the old API was not run)

- API: `net6.0` (out of support since November 2024), last commit 2023-07-30. Client: Create React App, React 17, Material-UI 4, last commit 2022-11-03; `npm audit` reports 224 advisories (23 critical, 64 high), mostly build tooling.
- **A push to `main` of either repo deploys to production** (Azure App Service `checkme-app-api`; Azure Static Web Apps). No tests run first.
- `GET /api/v1/Lists` returns every user's lists. `POST /api/v1/Resources` stores any file from anyone. CORS allows everything. The `timestamp` wait blocks a server thread without limit.
- Data loss: `PUT /Lists/{id}` discards its own merge; item calls fail after a restart until the list is read; a disconnected live-update subscriber makes later changes report `404`; no concurrency control on the stored document.
- Items are bare strings addressed in the URL: no ID, no quantity, renames change identity.
- Client: API calls are fire-and-forget; an offline edit is overwritten by the server copy on next start; the merge helper reads the wrong list. It registers no service worker, so browsers load whatever is deployed.
- The single API test is broken by inspection (wrong ID format in its mock, nothing awaited).

## What revision 2 changes

1. **Rebuild instead of repair.** Almost every defect comes from two choices: items as strings, and a whole list held in static memory and rewritten as one blob. Fixing v1 first would spend about a week on code the v2 model deletes. The API core is about 500 lines; rebuilding it with tests is cheaper and safer.
2. **No v1 compatibility layer.** The client is rebuilt against v2 and ships at the same moment. Because the old client has no service worker, every browser gets the new one on its next visit. Existing lists are imported with their IDs, so saved links keep working.
3. **SQLite replaces Azure Blob.** Transactions give correct concurrent edits and an ordered change log without hand-built locking.
4. **Hosting has a default** (D9) and Azure production stays untouched until cutover.
5. **Owner decisions no longer stop the line.** Each has a default and a gate.

## Decisions

| # | Decision | Why |
| --- | --- | --- |
| D1 | Rebuild the API inside this repo; v2 only; old code deleted. | Changes 1 and 2. |
| D2 | Items are objects with a stable `id` (client may supply it), `name`, `state`, optional `quantity` + `unit`. | Identity and amounts for sync and for InventoryService. |
| D3 | Sync is operation-based: small ops with an `opId`, applied once, ordered by the server; every applied op bumps the list `version` and is logged. Removal is final. | Retries are harmless; two people adding different items never conflict. |
| D4 | Offline is an outbox: apply locally, queue in IndexedDB, replay in order; on start send the outbox, then fetch changes since the last `version`. | No client-side merge logic. |
| D5 | Persistence: EF Core + SQLite, one file, migrations at startup. | Change 3. |
| D6 | Live updates: server-sent events carrying only the new `version`; the client then fetches changes. | One code path for live and catch-up. |
| D7 | (With accounts on, only for documents shared by link: D22.) A list ID is a secret link. No endpoint enumerates lists. File upload is removed. | Closes the open doors without adding accounts. |
| D8 | `net10.0` (LTS to November 2028); Vite, current React and MUI, TypeScript, Vitest. | Supported platforms. |
| D9 | **Hosting (owner 2026-12-14):** for now everything runs locally on the Engineering node for testing; no production deploy. Production shape (Azure; options in owner-questions Q-03) is deferred to CM-053. The local stack (CM-051) keeps the original shape: published APIs + built client on one origin, SQLite on local disk, backed up. | Owner wants to test locally first; the Azure static-web-app deploy of the old client cannot be reproduced here. |
| D10 | **Revised 2026-12-13 (owner):** no legacy import. The owner treats the `checkme` blob data as invalid, so v2 starts with an empty database; CM-020, CM-021 and CM-036 are dropped. | Owner: "assume the blob is filled with invalid data". |
| D11 | (With accounts on there is no address or key to enter: D21.) Inventory screens live in this client, talking to InventoryService directly with its API key (stored in the browser). | One app for the household; InventoryService stays API-only. |
| D12 | Agents commit on local branch `dev` in each repo. Pushing, merging to `main` and deploying are owner-approved steps. | A push to `main` is a production deploy today. |
| D13 | **Scan to check off (owner 2026-12-18).** An item may carry a `barcode`. The client scans with the camera and ticks the matching outstanding item; an unknown code is linked once by the user and remembered. Checkme itself never calls a product database; lookups go through InventoryService when it is configured. | The checklist stays usable alone; the second scan of a product needs no typing. |
| D14 | **Photo recognition (owner 2026-12-18)** of a single item, a receipt or a cart is offered when InventoryService has an engine configured. It only proposes ticks and additions; the user confirms. Photos are not stored. | A cart photo misses hidden items; a wrong automatic tick is worse than one extra tap. |
| D15 | **Revised by D21 for the shared service; still true for a brand that wants its own installation.** **White label (owner 2026-12-18).** Branding is a build-time brand file in the client (name, icons, colours, language, feature switches) plus a configured product name in each API. One deployment per brand; brands are for other businesses, each with its own installation; no shared instances, no accounts (owner 2026-12-22, CM-073). | Smallest model that lets the apps ship under another name without forking the code. |
| D16 | **Store sections and layout map (owner 2026-12-21; approved 2026-12-22).** A store is its own synced document with ordered sections and item placements ([stores-v2.md](stores-v2.md)); the shopping view groups outstanding items by section in walking order; then a schematic grid map. The device chooses the store for a list, and stores are shared by link, so the list contract does not change. No change feed or event stream (simpler than the lead's 12-21 note: stores are small and change rarely). Not scheduled: learned order, category defaults, layout files for the community, live sharing. Background: [analysis/store-layout.md](analysis/store-layout.md). | Grouping by section is useful alone; the map builds on it. |
| D17 | **Home brand (owner 2026-12-22: "surprize me").** The owner's own build is the brand `domako`: name Domako (from Bulgarian домакин, householder; reads the same in all three languages), deep teal with warm amber, dark mode, every feature on. The default brand stays Check-me. The local stack builds `domako`. The name was not checked for trademarks; do that before selling anything under it. | The owner is the first brand; the same code serves business customers. |
| D18 | **Languages (owner 2026-12-22: "localization is a must").** English, Bulgarian and Spanish in every brand. The language is the user's choice, else the browser's, else the brand's `language`. Texts live in typed catalogues in the client, split so a switched-off feature leaves no text in the build. APIs stay English: the client words errors from status and fields. User data is never translated. | New screens are written in all three languages from the start, so this comes before the store screens. |
| D19 | **Recognition is its own service with bring your own key (owner 2026-12-22).** RecognitionService (own local repo) holds the engines and the key; the app reaches it only through InventoryService. The key is entered in the app by whoever holds the admin key. Its decisions: that repo's docs/PLAN.md. | Each business pays its own provider; the browser never keeps or reads back a key. |
| D20 | **Share by QR code (owner 2026-12-23: "initially i intended to share list via perhaps a qr code scanned from the app"; "Yes add to backlog").** A list's share link is also shown as a QR code, and the app can scan such a code to open the list; the same for a store. The code holds the share link and nothing else, so D7 is unchanged: whoever can see the code can edit the list. Scanning takes only the ID from the code and opens it on this origin; the app never navigates to a scanned address. | Joining a household list without typing or sending a link; no accounts, no API change. |
| D21 | **One shared service with accounts (owner 2026-12-26: "yes ii approve").** Contract: [accounts-v1.md](accounts-v1.md). Accounts, sessions, parties and the document registry live in the gateway with their own SQLite file; services stay on loopback and trust the gateway's key and party headers. Sign-in by ASP.NET Core's own OpenID Connect and Facebook handlers: Google first, then Facebook, Okta or any other OpenID Connect provider by configuration; no passwords and no separate identity server. InventoryService keeps one database file per party. Everything is off by default, so an installation for one brand works as before. | The gateway already sees every call. One file per party keeps parties apart without touching the ledger or its rules, and makes export and deletion simple. |
| D22 | **Two ways to share (owner 2026-12-26: "both options: to join a household or to do a simple shopping for a one off event(but the second could be dropped if adds too much complexity)").** An invitation makes someone a member, after signing in. A list set to "anyone with the link" opens without an account, as links do today, until its party switches that off or ends the list. New lists of a household are for members only. Creating a list online needs an account; opening a shared one does not. | The one-off share is today's link and QR code plus one switch, so it costs little and stays. |
| D23 | **Lead's working assumptions,** easy to change later: a person can belong to several parties; roles are owner and member; no e-mail address is stored; accounts exist before anything is opened to the public. | Q-10 left these to be answered; none blocks the work. |
| D24 | **Offline checklist and pictures (Q-10).** Without an account a list lives on the device only, with no server call; signing in copies such lists to the account once. An item can carry one picture taken by the user, made smaller on the device; it belongs to the list item. | The app is useful before signing up; own photos raise no licence question. |
| D25 | **Recognition without setup (owner 2026-12-28: "the option to use inhouse key", "extremely obscure").** A household uses the installation's key within the allowance of its plan, or its own key if it wants. Plans (owner 2026-12-28): `free` with about 10 photos a month, `paid` with more, and `unlimited` for every account while testing. The gateway keeps each party's plan; only the operator changes it until there are payments. The photo button is always where it is used, and what is missing is asked for there, step by step. The app shows an unsure match as a question. RecognitionService PLAN R12, R13. | The owner could not find where the key goes; the button was hidden until everything was set up. |
| D26 | **Navigation with names (owner 2026-12-28: "the ui needs some love with more intuitive way to do things").** On a phone, a bar at the bottom with an icon and a word for each main place instead of six icons without names at the top; everything that is set once is in one place. | Icons alone have to be learned. |
| D27 | **Find on the shelf (owner 2026-12-29: "take a picture of the isle to find the products youre looking for").** A photo of an aisle is shown with a mark on every product of the list that was found on it. It ticks nothing: the product is not in the cart yet. RecognitionService PLAN R14. | Helps in a strange shop and with a product one does not know by sight. |
| D28 | **Match answers are remembered for the household (lead's recommendation of 2026-12-28 and 12-29; the owner answered "Continue" on 2026-12-29).** The user's yes or no to "Is "Pampers гащи" your "памперси"?" is kept in the household's inventory file and applied to the next photo. The newest answer wins, so a mistake is put right by answering or changing the match again. Only the same product name counts. | The same question at every purchase is a nuisance; the answer of one member helps all. |
| D29 | **One scan, straight to the camera (owner 2026-12-29: "just clicking the scan button to straight away open the camera and if needed to fall back to select image from gallery"; "the barcode scanner is good: just opens the camera, perhaps the rest can do the same?").** The scan button opens a live camera that reads barcodes by itself and has a shutter for a product, a receipt or a cart; the app finds out which it is. The gallery is a button in the camera. "Find on the shelf" has its own button and the same camera, because it ticks nothing. Changes D14 (choosing the kind) and D13 (a button of its own). Without https the phone's own camera opens instead. | Every step before the camera is one too many in a shop. |
| D30 | **Products and batches in the app (owner 2026-12-29, yes to recipes that make something to sell).** One recipe screen, "Sold" and "Made a batch". Words that fit any trade; tried on a bakery, a cafe and a 3D printing shop. InventoryService PLAN D20. | A sale is recorded in seconds at the counter, or nobody does it. |
| D31 | **Healthier eating and insights (owner 2026-12-29: "Nutrients monitoring for the whole family and suggestions"; "eating healthier but we can expand with other integrations in future"; "every week is fine"; "Charts showing trends").** A weekly page on food groups with up to three ideas, and charts of purchases, use and sales. For the household as a whole, from what is scanned anyway; off until switched on. Later: nutrients per portion for recipes, allergies, per-person views, other integrations. | Logging meals is a chore; health data of single persons needs consent and stricter rules first. |
| D32 | **Spending (owner 2026-12-30: "1 2 3 4 in that order").** Confirming a scanned receipt also keeps what was paid. A month's spending, by shop and food group, and prices that changed; for a business what a product costs and what is left of its price. InventoryService PLAN D22. The fiscal QR code on a Bulgarian receipt holds day, time and total (tried on the owner's receipts 2026-12-30): it is read on the device from the same photo, checks the reading, and shows when a receipt was scanned before. | One scan does it all; nothing new to learn. |
| D33 | **Will run out and use soon (owner 2026-12-30, second).** One short card on the lists page, not a new place to visit: what is probably running out, with "Add to the list", and what should be used soon. At most one question a day. InventoryService PLAN D23. Notices when the app is closed need https and come with the public address (CM-053). | The owner on rechecks: "this shouldnt be too invasive". |
| D34 | **Saved pictures help to find the pack (owner 2026-12-30, third).** "Find on the shelf" sends the small pictures of the items it looks for. The mark says whether it is that pack or another one of the kind. RecognitionService PLAN R19. | With twenty kinds of muesli on a shelf the name alone marks them all. |
| D35 | **A portal for small businesses, as an app of its own on the same service (owner 2026-12-30: "i need a portal for smes(separate app perhaps?)"; lead's choice).** Own address (`/business/`, later a subdomain), name, icon and start screen, made for a tablet at the counter and a computer in the office. Same sign-in, same accounts, same stock; one repo with the family app, sharing its parts, built as a second entry, so neither carries the other's code. A party is a `household` or a `business`; a business has the role `staff`, who sell and make but see no money. The family app keeps "Sold" and "Made a batch". First: today, selling, making, products and materials, spending and reports, team, stock from a spreadsheet. Not in it: a cash register, fiscal receipts, invoices, VAT, wages. Customer orders with a due date come next when a 3D printing shop says it prints to order. | A family should not see turnover, and a baker with floury hands needs large buttons rather than a shopping list. Two repos would mean doing everything twice. |
| D36 | **Ready for strangers (owner 2026-12-30, fourth).** What must be right before the address is public is built now; the address itself, the hosting (CM-053) and the sign-in with Google (CM-106) wait for the owner. | The gateway is the only guard between households. |
| D37 | **The home brand gets a new name and colours (owner 2026-12-31: "We need to rebrand this. The domako is aweful"; "do Restock as a temporary new"; "Lets try market or ink as colours"; "the personal and business can be separate brands").** The name is Restock until the owner settles on one, so the folder is called `home` and no file name carries the product name: the next change of name is one line in `brand/home/brand.json`. The family app is Market (tomato red `#b3261e` with leaf green `#2e7d32`; dark `#ffb4a9` and `#9bd49c`), the portal Ink (indigo `#3949ab` with coral `#d84315`; dark `#b6c4ff` and `#ffb59d`): the portal may have colours of its own, and the owner sees both on the test phone before choosing. Replaces the name and colours of D17; the rest of D17 stays. Still open with the owner: the final names, one per app; a name per country. No name was checked for trademarks. | Two apps on one home screen are told apart at a glance; a temporary name must be cheap to change. |
| D38 | **Adding to the inventory by hand, and a store by its aisles (owner 2026-12-31: "so far i havent been able to add anything to the inventory"; "its good that we have sections but perhaps an alternative map might be useful ad well based on isles").** Looked at on the test phone: the inventory has no button that adds an item; stock arrives only by ticking a list that somebody has connected to the inventory under the options of the list, which a new household has not done and is not told in a way one finds. So: "Add item" in the stock, and connecting a list in one tap where the app today explains how. Aisles, the lead's reading: most shops are known by aisle numbers, and drawing boxes on a grid is more than many will do. A section may carry the number of its aisle; from that the app draws the aisles itself, with no drawing by the user, beside the drawn layout where a store has both. Open with the owner (Q-15): whether this is what was meant. | What one cannot start is not used; a map nobody has to draw is a map more people have. |
| D39 | **What a list costs at each supermarket, from published prices (owner 2027-01-02: "can we have an estimate of the list based on the published prices so that a person can compare them").** Source: the daily open data of the Commission for Consumer Protection, not the web sites of the chains; what is in it and its traps: analysis/published-prices.md. Lives in Checkme.API, because it belongs to a list and is the same for everybody; a database file of its own, off by configuration, only for installations in Bulgaria. An item is matched by category first, then words and size. Shops are compared on the same items: what a shop has no price for is shown and never counted as zero. Everything is called an estimate, with its date and source. The place is chosen by the user, never asked from the phone. | The large chains publish no barcodes, so a match can be wrong; people must see what was matched and be able to change it. The duty to publish ends 2027-08-09 unless it is extended, so nothing else may depend on it. |

## Milestones

Sizes: S = 0.5d, M = 1.5d. Estimates compare options; they are not commitments.

| Milestone | Backlog | Track | Gate (evidence) | Effort |
| --- | --- | --- | --- | --- |
| M0 Foundations | CM-001..004 | API | Both repos on `dev`; `./scripts/check.sh` green in the API repo; deploy-on-push removed from the `dev` workflows | 3d |
| M1 API v2 | CM-010..017 | API | Contract tests cover every rule in api-v2.md; two concurrent writers lose nothing; `openapi-v2.json` published | 8d |
| M2 Legacy import | dropped (D10) | - | - | 0d |
| M3 Client | CM-030..037 | Client | Offline add survives reload and reaches the server once; change in one browser shows in another; no critical/high advisories in runtime dependencies | 9d |
| M4 Inventory screens | CM-040..043 | Client | Owner walks intake -> assign -> deduct -> reorder in the app against local services | 5d |
| M5 Cutover | CM-050..053 | API | Local stack runs on the node; owner picks production hosting (CM-053); restore drill done; production switched; old Azure app stopped | 2.5d |
| M6 Barcode on items | CM-060, CM-072 | API | Contract carries `barcode`; API runs under another product name | 1d |
| M7 Scan and recognise | CM-061..065 | Client | Scanning a known product ticks it; an unknown one is linked once; a photo yields a confirmation sheet and applies only what is confirmed | 6d |
| M8 White label | CM-070, CM-071, CM-073 | Client | The sample brand builds with its own name, icons and colours and runs as a plain checklist | 2.5d |
| M9 Home brand and languages | CM-074..077, INV-091 | Client + API + Inventory | The local stack shows the home brand in English, Bulgarian and Spanish; no English text left on a screen in the other two; Cyrillic names match whatever their case | 5d |
| M10 Store sections | CM-080, CM-082, CM-083 | API + Client | Items on a list show grouped by section in walking order, also offline; a second device opens the same store by link | 5d |
| M11 Store map | CM-081, CM-084, CM-085 | API + Client | A map drawn on a phone-sized screen highlights the sections that still hold outstanding items | 3.5d |
| M12 Recognition service | CM-086, CM-087 (with REC-001..007, INV-092) | API + Client | A key entered in the app makes the photo button appear; photos are answered through RecognitionService | 3d |
| M13 Share by QR code | CM-088..090 | Client | One phone shows a list's code, a second one scans it in the app and both see the same list; the same for a store | 2d |
| M14 Accounts and households | CM-091..100, INV-093..095 | API + Client + Inventory | On the local stack with test sign-in: two people in one household see the same lists and stock, a third account sees neither, and a guest opens a one-off list by QR code without signing in | 15d |
| M15 Own key per household | REC-008, INV-096, CM-105 | Recognition + Inventory + Client | Two households use different keys and limits; neither can see or spend the other's | 4d |
| M16 Offline checklist and pictures | CM-101..104 | Client + API | A list made without a server survives a reload and arrives once in the account after signing in; a picture taken on one device shows on another | 5.5d |
| M19 Easier to use | CM-110..114 | A new user gets from an empty list to a confirmed receipt without a menu, a key or an unlabelled icon | 5.5d |
| M20 Insights | CM-126, CM-127 (with REC-016, INV-106, INV-107) | Recognition + Inventory + Client | A household sees its basket by food group with three ideas; a shop sees its sales per week | 5d |
| M21 Spending | CM-128..130 (with REC-017, INV-109..112) | Recognition + Inventory + Client | The owner's receipt shows up in the month's spending with the right total; a muffin and a printed part show what they cost | 9d |
| M22 Saved pictures | CM-133 (with REC-018, INV-115) | Recognition + Inventory + Client | On a shelf of muesli the one on the saved picture is marked | 3d |
| M23 Business portal | CM-134..138 (with INV-116, INV-117) | API + Inventory + Client | On the test phone a bakery and a 3D printing shop are set up, sell, make and see their day; a member of staff sees no price anywhere | 12d |
| M24 Ready for strangers | CM-139, CM-140 (then CM-053, CM-106) | API + Client | Limits hold against one person with many households; a security review has no open finding | 3d |
| M25 Rebrand | CM-144, CM-145 | Client + API | The test phone shows Restock in red and green and its portal in indigo; the old name is on no screen and in no file but the history | 1d |
| M26 Add by hand, aisles | CM-146, CM-147, CM-148 | Client + API | On the test phone a new household has an item in stock within a minute of opening the inventory; a store with aisle numbers shows its aisles while shopping without a drawn map | 4d |
| M27 Compare shops | CM-150..152 | API + Client | On the test phone a list of everyday goods in Bulgarian shows an estimate for at least five chains in Sofia, compared on the same items, and every match can be seen and changed | 4.5d |
| M17 Will run out | CM-131, CM-132 (with INV-113, INV-114) | Inventory + Client | With eight weeks of made-up history the lists page names what runs out and what to use soon | 6d |
| Later, not scheduled | - | Inventory + Client | Place codes, a photo of the cupboard as a recheck, several shots of one cart as one trip (60 minutes); self-checkout with supermarkets (owner 2027-01-02): analysis/platform-direction.md | - |
| M18 Products and batches | CM-124, CM-125 (with INV-103..105) | Inventory + Client | "Sell 3 muffins" and "a batch of 20 muffins" as one step each | 5d |

The Client track can start CM-030 as soon as CM-001 is done and needs CM-016 from CM-032 on. M4 needs InventoryService M2-M4 for the matching screens.

## Order across projects

```
Checkme API:     M0 -> M1 -> M2 ---------------------------> M5 cutover
Checkme client:  CM-030/031 -> (CM-016) -> rest of M3 -> M4 -^
Inventory:       M0 -> M1 -> M2 (INV-034 needs CM-016) -> M3 -> M4 -> M5 with cutover
```

Three agents can work at once, one per repo. The only cross-repo waits are CM-016 (contract published) and the M4 screens.

## Owner gates (none blocks earlier work)

| Gate | What the owner does | Default until then |
| --- | --- | --- |
| CM-002 | Approve pushing `dev` branches to GitHub | Work stays local on the node |
| CM-053 | Production hosting shape and domain (deferred) | Everything runs locally |
| CM-106 | Register the app with Google (then Facebook, Okta) and enter the client secrets privately | Test sign-in on the local stack |
| CM-052 | Approve production cutover | Azure production keeps running the old version |

## Risks

- **Unknown production usage.** Nobody has checked how many lists exist or whether anyone else uses the public app. The import keeps every list; CM-021 reports the count before cutover.
- **Open tabs at cutover** keep the old client until reloaded and will see errors. Accepted; the cutover note tells users to reload.
- **Hosting choice changes late.** Packaging is one task (CM-051); a server database would add one provider-swap task per service.
- **Phone cameras need HTTPS.** Scan and photo features are built and tested on the node (Chromium fake camera) but cannot be used from a phone until production hosting exists (CM-053).
- **iPhone scanning** depends on the bundled fallback library; it is tested by component tests only until a real device can reach the app.
- **The gateway is the only guard** between parties once accounts are on: a mistake there shows one household another's data. Each rule of accounts-v1.md has a test, and the services listen on loopback only.
- **List ID as the only secret** remains for documents shared by link, by design (D7, D22). Rate limiting and no enumeration are the mitigations.
