# Checkme plan (Checkme.API + Check-me client)

Revision 2 (2026-12-12). **Set by the boss agent; the owner put all design choices on the table.** Revision 1 (same day, repair-then-extend) is replaced.
Work queue: [BACKLOG.md](BACKLOG.md). Contract: [api-v2.md](api-v2.md). Sister plan: `/home/openclaw/workspaces/InventoryService/docs/PLAN.md`.

## Goal

Relaunch Checkme as a small, dependable shared checklist and the household's front door:

1. Nothing a user types is lost - offline, on a bad connection, or when two people edit at once.
2. The service is safe to leave on the public internet.
3. InventoryService can read purchases and add items through a stable contract.
4. The same web app shows the inventory screens (intake, stock, deductions, reorder).

Out of scope: accounts and login, native apps, file attachments.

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
| D7 | A list ID is a secret link. No endpoint enumerates lists. File upload is removed. | Closes the open doors without adding accounts. |
| D8 | `net10.0` (LTS to November 2028); Vite, current React and MUI, TypeScript, Vitest. | Supported platforms. |
| D9 | **Hosting (owner 2026-12-14):** for now everything runs locally on the Engineering node for testing; no production deploy. Production shape (Azure; options in owner-questions Q-03) is deferred to CM-053. The local stack (CM-051) keeps the original shape: published APIs + built client on one origin, SQLite on local disk, backed up. | Owner wants to test locally first; the Azure static-web-app deploy of the old client cannot be reproduced here. |
| D10 | **Revised 2026-12-13 (owner):** no legacy import. The owner treats the `checkme` blob data as invalid, so v2 starts with an empty database; CM-020, CM-021 and CM-036 are dropped. | Owner: "assume the blob is filled with invalid data". |
| D11 | Inventory screens live in this client, talking to InventoryService directly with its API key (stored in the browser). | One app for the household; InventoryService stays API-only. |
| D12 | Agents commit on local branch `dev` in each repo. Pushing, merging to `main` and deploying are owner-approved steps. | A push to `main` is a production deploy today. |
| D13 | **Scan to check off (owner 2026-12-18).** An item may carry a `barcode`. The client scans with the camera and ticks the matching outstanding item; an unknown code is linked once by the user and remembered. Checkme itself never calls a product database; lookups go through InventoryService when it is configured. | The checklist stays usable alone; the second scan of a product needs no typing. |
| D14 | **Photo recognition (owner 2026-12-18)** of a single item, a receipt or a cart is offered when InventoryService has an engine configured. It only proposes ticks and additions; the user confirms. Photos are not stored. | A cart photo misses hidden items; a wrong automatic tick is worse than one extra tap. |
| D15 | **White label (owner 2026-12-18).** Branding is a build-time brand file in the client (name, icons, colours, language, feature switches) plus a configured product name in each API. One deployment per brand; no shared instances and no accounts until CM-073 says otherwise. | Smallest model that lets the apps ship under another name without forking the code. |
| D16 | **Store sections and layout map (owner 2026-12-21; PROPOSED, base idea only).** When a list is used for shopping it can be linked to a store and its items grouped by the section of the shop where they are found, in walking order. Later layers: a schematic layout map, and community-shared layouts (file export/import first; live sharing needs accounts and is a separate decision). Analysis for later review: [analysis/store-layout.md](analysis/store-layout.md). Not scheduled: no tasks in BACKLOG.md yet. | Owner request. Grouping by section is useful alone; the map and the community build on it. |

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
| M9 Store sections (proposed, D16) | not yet in BACKLOG.md | API + Client | To be defined after the owner reviews analysis/store-layout.md | about 4-5d for the core layer |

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
| CM-052 | Approve production cutover | Azure production keeps running the old version |
| CM-073 | Say who the white-label brands are for and whether brands may share an instance | One deployment per brand, no shared instances |
| D16 review | Review analysis/store-layout.md; say whether community means file export/import or live shared layouts (accounts) | Base idea only; no tasks scheduled |

## Risks

- **Unknown production usage.** Nobody has checked how many lists exist or whether anyone else uses the public app. The import keeps every list; CM-021 reports the count before cutover.
- **Open tabs at cutover** keep the old client until reloaded and will see errors. Accepted; the cutover note tells users to reload.
- **Hosting choice changes late.** Packaging is one task (CM-051); a server database would add one provider-swap task per service.
- **Phone cameras need HTTPS.** Scan and photo features are built and tested on the node (Chromium fake camera) but cannot be used from a phone until production hosting exists (CM-053).
- **iPhone scanning** depends on the bundled fallback library; it is tested by component tests only until a real device can reach the app.
- **List ID as the only secret** remains, by design (D7). Rate limiting and no enumeration are the mitigations.
