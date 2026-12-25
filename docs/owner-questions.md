# Owner questions - InventoryService + Checkme

The single list of decisions waiting on the owner. Agents keep working on the working assumption until answered.
**Relaying an answer:** quote the owner verbatim under the question, set Status to ANSWERED with the date, commit on `dev`. The lead role then updates PLAN/BACKLOG.

## Q-01 Push `dev` branches to GitHub (INV-002, CM-002)
- Status: ANSWERED 2026-12-13. Owner: "yes they can push the dev"
- Question: may the agents push `dev` of InventoryService, Checkme.API and Check-me to origin? Pushing `dev` does not deploy; only `main` does.
- Working assumption: everything stays local on the node.

## Q-02 Export of the production `checkme` blob container (CM-021)
- Status: ANSWERED 2026-12-13. Owner: "assume the blob is filled with invalid data". Result: no export and no import; CM-020, CM-021, CM-036 dropped; PLAN D10 revised.
- Question: export the container to a folder on the node outside any repo, so the import can be rehearsed on real data.
- Working assumption: the import is tested on sample files only.

## Q-03 Hosting (CM-050, CM-053, INV-061; Checkme PLAN D9)
- Status: ANSWERED for now 2026-12-14: "if testing id have this whole thing local for the timebeing". Everything runs locally (CM-051); production hosting deferred to CM-053. Earlier, PARTLY ANSWERED 2026-12-13. Owner: "if its the azure deploy for check me then yeah confirmed". The default (D9) was not Azure, so the owner's intent is read as: stay on Azure. Open: which Azure shape (see options below).
- Options on Azure: (a) one small Linux VM on Azure running D9 as written (SQLite on local disk, reverse proxy, both APIs, one origin); (b) App Service for each API with a managed database (Azure SQL or PostgreSQL Flexible) instead of SQLite, client on Static Web Apps; (c) App Service with SQLite on its /home share (cheap, but SQLite on a network share risks corruption).
- Question: confirm one Linux host running both APIs and the client behind a TLS reverse proxy on one origin, or choose another; name the host and domain.
- Working assumption: everything runs locally.

## Q-04 Real shopping-list ID for inventory intake (INV-035)
- Status: OPEN
- Question: which Checkme list feeds intake? Give the ID privately; it goes into configuration, not the repo.
- Working assumption: a throwaway test list.

## Q-05 Production cutover (CM-052, INV-061)
- Status: OPEN (not needed before M5)
- Question: approve the switch from the Azure app to the new services, and the deploy.
- Working assumption: Azure production keeps running the old version.

## Q-06 Store sections and layout map (PLAN D16; docs/analysis/store-layout.md)
- Status: ANSWERED 2026-12-22. Asked to schedule the home brand, sections and map in that order, the owner said: "1 yes". Community sharing (layout files or live) was not part of that question and stays unscheduled.
- Lead recommendation: approve layer 1 (sections, private) as the first step; community means file export/import, no accounts.
- Owner request 2026-12-21: "the checklist part of the project: when used in the context of shopping id like to also have a way to group products based on the location in the supermarket where they can be found. Maybe parhaps provide a map of the locations layout (could be community driven)". Then: "Document it in the plan as the base idea also add your analysis to be reviewed at a later stage".
- Question: after reviewing the analysis, is file export/import of layouts enough for "community", or should live shared layouts (which need accounts) be planned?
- Working assumption (community only): no sharing beyond a store's link.

## Q-07 Recognition engine (now REC-007)
- Status: PARTLY ANSWERED 2026-12-22. Owner: "in any case id extract this as a dedicated microservice"; asked about "byok"; to a new local repo with BYOK included: "yes do so". Open: an API key (entered privately) and 10 real photos for the trial.
- Question: local model on the owner's Ollama host, or a hosted model (key given privately, cost per photo)? Also 10 real photos (items, receipts, carts) for the trial.
- Working assumption: recognition is built and tested against the fake; the feature stays hidden.

## Q-08 White-label terms (CM-073)
- Status: ANSWERED 2026-12-22. Owner: "yes other businesses", confirming the lead's proposal "for other people or businesses, with a separate installation for each". The owner also asked what customization is envisioned for own use; no decision on that yet.
- Question: are the brands for the owner's own use, or for other people or businesses? May brands share an instance?
- Working assumption: one deployment per brand, no shared instances, no accounts.

## Q-09 Own brand and languages (PLAN D17, D18)
- Status: ANSWERED 2026-12-22. Owner on name and colour: "surprize me". On languages: "i can do with english but localization is a must (id like to have bulgarian and spansih as a start apart from en".
- Lead's choice: Domako, teal and amber (D17). Easy to change: one folder, `brand/domako/`.

## Q-10 Platform direction: inventory first, accounts, one shared service (docs/analysis/platform-direction.md)
- Status: OPEN. Owner 2026-12-24 and 2026-12-25 described the product as an inventory service for individuals and small businesses with the checklist as one view of it, sign-in through outside providers "at some point", an offline checklist without registration, and "a single service (serving many individuals or SMEs)" with white label or a separate installation for a big brand. Written up as a proposal; not yet approved as a plan change.
- Question: approve the direction, and answer its seven open decisions (forecasting, sharing without an account, parties and roles, sign-in service, when, data, withdrawing Q-08).
- Working assumption: the plans stay as they are (secret links, API key, one installation per brand) until the owner approves. Note: this contradicts the answer recorded under Q-08.
