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
- Status: REPLACED by Q-10 on 2026-12-26 for shared instances and accounts. ANSWERED 2026-12-22. Owner: "yes other businesses", confirming the lead's proposal "for other people or businesses, with a separate installation for each". The owner also asked what customization is envisioned for own use; no decision on that yet.
- Question: are the brands for the owner's own use, or for other people or businesses? May brands share an instance?
- Working assumption: one deployment per brand, no shared instances, no accounts.

## Q-09 Own brand and languages (PLAN D17, D18)
- Status: ANSWERED 2026-12-22. Owner on name and colour: "surprize me". On languages: "i can do with english but localization is a must (id like to have bulgarian and spansih as a start apart from en".
- Lead's choice: Domako, teal and amber (D17). Easy to change: one folder, `brand/domako/`.
- Owner 2026-12-31: "We need to rebrand this. The domako is aweful"; then "do Restock as a temporary new" and "Lets try market or ink as colours". Now D37: Restock, the family app in Market, the portal in Ink, folder `brand/home/`. The final names are still the owner's to choose.

## Q-10 Platform direction: inventory first, accounts, one shared service (docs/analysis/platform-direction.md)
- Status: ANSWERED 2026-12-26 on the direction and on sharing. Owner: "1 the new direction is the accounts and all? If so then yes ii approve", and on a list's QR code: "Id expect both options: to join a household or to do a simple shopping for a one off event(but the second could be dropped if adds too much complexity)". Result: PLAN D21 to D24, contract accounts-v1.md, tasks CM-091..106, INV-093..096, REC-008. This withdraws Q-08's "no shared instances, no accounts".
- Still open, needed before M17 and M18 are split into tasks: how estimates and rechecks behave, and products and batches (platform-direction.md, decision 1). The lead's assumptions on the rest are PLAN D23.
- Background: Owner 2026-12-24 and 2026-12-25 described the product as an inventory service for individuals and small businesses with the checklist as one view of it, sign-in through outside providers "at some point", an offline checklist without registration, and "a single service (serving many individuals or SMEs)" with white label or a separate installation for a big brand.
- Question: approve the direction, and answer its seven open decisions (forecasting, sharing without an account, parties and roles, sign-in service, when, data, withdrawing Q-08).
- Working assumption: PLAN D23.

## Q-11 Included photo recognition (PLAN D25, RecognitionService R13)
- Status: MOSTLY ANSWERED 2026-12-28. Owner: "id like to have the option to use inhouse key(we will be billing them for some service anyway)"; "It should be part of the paid option but perhaps a free limited (10images etc) service can be provided. For testing all accounts should be unlimited".
- Still open, does not block the work: how many photos the paid plan has, and what it costs.
- Working assumption: the 10 free photos are per month and household; paid 100 a month. Before sign-up is open to the public: a household is free to create, so one person could collect many free allowances; count per account or limit new households then.

## Q-12 Order of the next topics (PLAN D32, D33)
- Status: ANSWERED 2026-12-30. Asked to order (1) spending and cost, (2) forecasts and expiry, (3) search with saved pictures, (4) opening it to others, the owner said: "1 2 3 4 in that order and also i need a portal for smes(separate app perhaps?)".

## Q-13 Business portal (PLAN D35)
- Status: ANSWERED in part 2026-12-30. Owner: "i need a portal for smes(separate app perhaps?)". The lead chose a separate app on the same accounts and stock (D35).
- Open, does not block the work: do the 3D printing friends print to order with a due date (then customer orders come next), or for stock? What annoys them most today?
- Working assumption: no customer orders in the first version; the portal is called "Restock Business" (D37).

## Q-14 A public address (PLAN D36; CM-053, CM-106, Q-03)
- Status: OPEN, needed when M24 is done.
- Question: which web address (the owner has to register a name), and one small Linux machine on Azure (Q-03, option a) or elsewhere?
- Working assumption: option a. Nothing is exposed until the owner says so.
- To agree on before it is public (docs/reviews/public-readiness.md, point 3): after an account is deleted, a code that cannot be turned back into the person is kept until the end of the month, so that signing up again does not give new free photos; and backups keep deleted data until they are replaced. Both go into the privacy notice. Lead's assumption: yes; the public installation starts with an empty database.

## Q-15 A map by aisles (PLAN D38; CM-147, CM-148)
- Status: OPEN, does not block the work.
- Owner 2026-12-31: "the map.of the shop...its good that we have sections but perhaps an alternative map might be useful ad well based on isles".
- Question: is this it: each section gets the number of its aisle, and the app draws the aisles itself, beside the drawn layout? Or should an aisle be more (two sides, a name, products placed along it)?
- Owner 2027-01-01: "all markets have aisles and various sections can be really close by or even sharing an aisle. Also the aisles form the markets layout naturally and build coridors". So aisles are the first way to lay out a store, not a second map; CM-148 rewritten before it started.
- Still open: does a section need to lie in two aisles (drinks over aisles 4 and 5), or on one side of a corridor (left, right)? Both need a change of the contract.
- Working assumption: a section is in one aisle, in an order along it, no sides; the app draws the corridors.

## Q-16 Published prices (PLAN D39; CM-150..152)
- Before the public address opens: ask the Commission for Consumer Protection whether its open data may be shown in an app that also has paid plans. Assumption until then: yes, with the source named, as the terms of kzp.bg say for its site; used on the test phone only.
- The duty to publish ends 2027-08-09. Assumption: the comparison is switched off if the data ends.
