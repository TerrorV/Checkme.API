# Stores - contract (part of API v2)

Status: specified 2026-12-22 (PLAN.md D16); stores built by CM-080, the map (`map`, `box`, `setMap`, `setBox`, rule 7) by CM-081 (both 2026-12-22); aisles (`aisle`, `setAisle`, rule 9) by CM-147 (2027-01-01, PLAN.md D38). Change only through a backlog task. Errors, limits, number and time formats, rate limiting and secrecy are those of [api-v2.md](api-v2.md). The machine-readable form is the same `openapi-v2.json`.

A store is a document of its own, next to lists. Its GUID is its access secret; no endpoint lists or searches stores. A store never refers to a list and a list never refers to a store: which store is used for a list is chosen on the device. The list contract and InventoryService are therefore unchanged.

## Types

```
Store     { id: guid, version: int, name: string(1..100), sections: Section[], placements: Placement[], map?: Map }   // order of placements has no meaning
Section   { id: guid, name: string(1..60), box?: Box, aisle?: int(1..99) }   // array order = walking order
Placement { name: string(1..200), barcode?: string(8..14 digits), sectionId: guid }
Map       { columns: int(4..40), rows: int(4..40), entrance?: { x: int, y: int } }
Box       { x: int, y: int, width: int(>=1), height: int(>=1) } // grid cells, 0-based, inside the map

StoreOp   { opId, type: "renameStore",   name }                                // opId: guid, as in api-v2.md
        | { opId, type: "addSection",    sectionId, name, beforeSectionId? }   // absent = at the end
        | { opId, type: "renameSection", sectionId, name }
        | { opId, type: "moveSection",   sectionId, beforeSectionId? }         // absent = to the end
        | { opId, type: "removeSection", sectionId }                           // its placements go too
        | { opId, type: "place",         name, barcode?, sectionId }
        | { opId, type: "unplace",       name }
        | { opId, type: "setMap",        map? }                                // absent removes the map and every box
        | { opId, type: "setBox",        sectionId, box? }                     // absent clears
        | { opId, type: "setAisle",      sectionId, aisle?: int(1..99) }       // null or absent clears
StoreOpResult { opId, status: "applied" | "duplicate" | "noop" | "rejected",
                reason?: "name_taken" | "not_found" | "store_full" | "no_map" | "out_of_bounds" }
```

## Endpoints

| Call | Result |
| --- | --- |
| `POST /stores` body `{ id?: guid, name }` | `201` Store (version 0), `Location`. `400` malformed or empty GUID. `409` if a store has the id. |
| `GET /stores/{storeId}` | `200` Store with `ETag: "<version>"`; `304` (no body, same `ETag`) when `If-None-Match` names the current version; a list of tags, weak tags and `*` work as in RFC 9110. `404`. |
| `POST /stores/{storeId}/ops` body `{ ops: StoreOp[] }` (1..100) | `200 { version, results: StoreOpResult[] }`. `400` malformed, `404` unknown store. |

Every call can also answer `429`, and one with a body `413`, as in api-v2.md. Browsers may read `ETag` cross-origin.

There is no change feed and no event stream: a store is small and changes rarely, so clients read it whole, and only when its version moved.

## Rules

1. Ops in a batch apply in order, in one transaction; each op that changes something raises `version` by one. An `opId` is applied at most once per store; a repeat returns the stored result (with its `reason`) as `duplicate`, even if the op would succeed now. An op that changes nothing is a `noop`, e.g. moving a section to where it is or before itself.
2. Names are trimmed. Section names are unique per store, and placement names are unique per store, both ignoring case for all scripts (`Мляко` = `мляко`), as list item names are. A section name in use: `rejected`, `name_taken`. A section may change the case of its own name.
3. `addSection` with a `sectionId` that exists, or existed: `duplicate`. Removal is final. An unknown or removed `sectionId` or `beforeSectionId`: `rejected`, `not_found`. When several reasons apply, the first of `not_found`, `name_taken`, `store_full`, `no_map`, `out_of_bounds` is given.
4. `place` creates or replaces the placement with that name, which takes the spelling given last. An absent barcode keeps the one it has. A barcode belongs to one placement at most: giving it to another name takes it off the first, which stays where it is; that is one change (one version).
5. `unplace` of an unknown name: `noop`.
6. Lookup for a list item, done by the client: the placement with the item's barcode first, then the one with its name; otherwise the item is unsorted.
7. `setMap` and `setBox` that would leave a box or the entrance outside the map: `rejected`, `out_of_bounds`. `setBox` with a box while there is no map: `rejected`, `no_map`. Boxes may overlap; the client warns. `setMap` replaces the whole map, so without `entrance` it has none; the boxes stay. Clearing the map with all its boxes is one change (one version). A removed section takes its box along. A position outside the map, also a negative one, is `out_of_bounds`; a map size outside 4..40, a width or height below 1, or a missing number is a `400`.
8. Limits: 100 sections and 2,000 placements per store (`rejected`, `store_full`). Removed sections do not count, and `place` on an existing name still works in a full store.
9. `setAisle` gives a section the number of its aisle, in place of the one it has, or takes it away. Several sections may share an aisle, and a store needs no map for it. A number outside 1..99 or one that is not whole is a `400`, as a wrong map size is; an unknown or removed `sectionId` is `not_found`. A new section has no aisle, and only `setAisle` and `removeSection` touch it: renaming or moving the section, `setBox` and `setMap` (also clearing the map) leave it alone, and the aisle changes neither the walking order nor the map. A client that does not know aisles can therefore ignore the field and never clears it. A removed section takes its aisle along.
