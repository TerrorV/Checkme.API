# Store sections and layout map - analysis (draft for later review)

Status: **Approved 2026-12-22 for sections and map (PLAN D16, [stores-v2.md](../stores-v2.md) is what gets built); the rest is background.** Originally: DRAFT, unreviewed. Written 2026-12-21 by the main assistant after the owner's request in the Personal Inventory topic. The base idea is recorded in PLAN.md as D16 (proposed). Nothing here is scheduled: no tasks are in BACKLOG.md, so no agent will pick it up until the owner has reviewed this and the lead role turns it into tasks.
This analysis comes from general knowledge and the existing plan. The Checkme code was not inspected for it, and existing open-source tools were not surveyed (see "To verify at review").

## The request (owner, 2026-12-21, verbatim)

"the checklist part of the project: when used in the context of shopping id like to also have a way to group products based on the location in the supermarket where they can be found. Maybe parhaps provide a map of the locations layout (could be community driven)"

"Document it in the plan as the base idea also add your analysis to be reviewed at a later stage"

## Proposed shape: three layers

Each layer is useful without the next one.

### Layer 1 - store sections, private (the core)
- A list can be linked to a **store**. A store has ordered **sections** (Produce, Bakery, Dairy, Aisle 3, Checkout).
- Each item maps to a section per store. The first time an item is met in a store the user picks its section; the app remembers it (keyed by normalised item name, and by barcode when the item has one, see D13).
- The shopping view groups outstanding items by section in walking order; items without a section go in an "Unsorted" group at the end. Ticked items collapse as today.
- Section order can be learned from the order in which the user ticks items in that store, so the route improves with use. This needs a minimum number of samples and must stay editable by hand.
- Barcode items can get a default section from product categories (Open Food Facts, via InventoryService when configured), so the first placement is mostly a confirm.

### Layer 2 - schematic layout map
- A simple grid editor: drag section boxes, mark the entrance. Phone friendly, quick to make.
- The shopping view can show the map with the sections that still hold outstanding items highlighted.
- Schematic on purpose. A true floor plan costs much more and adds little. OpenStreetMap has indoor tagging but supermarket coverage is believed to be thin; use it, if at all, only to identify the store, not for the layout. (To verify.)

### Layer 3 - community
- **Light version, no accounts:** export and import a store layout (sections, order, grid positions, item-to-section mappings) as a JSON file, shared through a public repository or a simple gallery. Someone maps a store once, others import it. Stores of one chain often share a layout, so a layout can be keyed by chain plus store.
- **Live version:** shared layouts with corrections, voting and moderation. This needs accounts (or at least identities), which conflicts with the plan's "no accounts" scope and the one-deployment-per-brand model (D15, CM-073). Treat it as a separate decision, only if the product becomes a public service.
- Shared data must contain layouts and item mappings only, never lists, never personal data. Choose an explicit licence for contributed layouts before accepting any.

## How it fits the existing system
- Lives in Checkme (list model and client). InventoryService changes little: reorder suggestions arrive with their section, and the category-to-section default needs a product category from the lookup (INV-071).
- Not blocked by HTTPS hosting (CM-053); buildable and testable on the node.
- Respect D7 and D15: no list enumeration, no accounts by default. A brand feature switch (CM-070/071) should be able to turn the section feature off so a plain checklist stays plain.

## Design questions for review
1. **Where store layout data lives.** Stores and placements are not list data. Options: a new part of the API with its own versioning, or reuse the op-based sync (D3) with a store as a second synced document. Offline behaviour (D4) must hold: the shopping view must work in a shop with poor reception.
2. **Item identity.** Items are keyed by name (barcode optional). Mapping by normalised name breaks on spelling, plurals and language ("milk" vs "milk 2L"); the same open question exists for inventory matching. Decide the normalisation and whether a barcode wins over a name.
3. **Per store versus per chain.** A mapping per store is exact but slow to build; per chain is fast but wrong where layouts differ. A chain default with per-store overrides is likely right.
4. **Learned ordering.** How many ticks before the order is trusted, and how to handle a trip in a different direction or a partial trip.
5. **Store identity.** A name chosen by the user, or a location (privacy-sensitive; device location must not be sent without consent).
6. **Several sections per item** (the same item stocked in two places): support it or not.
7. **Community moderation and licence**, if live sharing is ever wanted (Layer 3, live version).

## Risks
- Community data quality and abuse, if live sharing is ever built.
- Layouts change when stores are refitted; stale data needs a cheap "this is wrong" correction.
- Scope creep: a precise floor-plan editor is expensive and not needed for grouping.
- A mapping built on names carries the same matching problems as the rest of the system.

## Suggested order if the owner approves
1. Section data model and contract (API track), then store and section management plus placement in the client, then the grouped shopping view with Unsorted.
2. Learned ordering.
3. Barcode and category defaults (needs CM-060 and INV-071).
4. Schematic map editor and map view.
5. Layout export and import.
6. Live community sharing only after a separate decision on accounts.

Rough size, not a commitment: layer 1 about 4-5 days of agent work, layer 2 about 3 days, export/import about 1.5 days.

## To verify at review
- Existing open-source tools or datasets for supermarket layouts or store-section data (run the existing-solutions check before building anything custom).
- OpenStreetMap indoor-mapping coverage for supermarkets, and its licence terms for reuse.
- Open Food Facts category taxonomy and its licence conditions for commercial use.
- Fit with the actual Checkme list and item model in api-v2.md.

## Review notes (lead, 2026-12-21) - recommendations, not yet approved by the owner

Checked against docs/api-v2.md and by a short web search (search summaries only; no candidate was installed or its code read).

Findings:
- **Contract fit.** A List today holds only an id, a version and items: no name, type or store link. Live item names are already unique per list after trimming and ignoring case (rule 4), so that is the natural key for a placement.
- **Prior art exists.** Groceries (davideshay/groceries), KitchenOwl, LenoreShop and Groce all describe ordering or grouping by aisle or category. That supports layer 1. Adopting one would replace Checkme rather than extend it, so building layer 1 here still makes sense; look at their store setup before designing ours.
- **OpenStreetMap.** It has an indoor tagging scheme, but the search found no shelf or aisle convention for shops and no coverage figures. Do not depend on it for layouts.
- **Open Food Facts.** Open Database License: commercial use allowed, attribution required, share-alike on publicly used adapted databases. Keep its data in its own cache table, show the attribution, and do not mix it into shared layouts without reading the full terms. This also applies to INV-071 and CM-063.

Recommended answers to the design questions:
1. A store is a second synced document with its own GUID as its secret, using the same op and change-feed pattern as a list. No enumeration, works offline, and a household shares a store by sharing its link.
2. Barcode first, then the trimmed, case-insensitive name (same rule as the list). No plural or language matching at first; a miss lands in "Unsorted" and costs one tap.
3. Per store, with "copy from another store" instead of chain defaults.
4. Manual order first. Learned order comes later, as a suggestion the user accepts.
5. A name typed by the user. No device location.
6. One section per item and store at first.
7. Community = file export/import. Live sharing only if accounts are ever approved.

Proposed first step after approval: layer 1 only.
