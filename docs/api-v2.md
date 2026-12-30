# Checkme API v2 - contract

Status: specified 2026-12-12 (PLAN.md decisions D2-D7); built by CM-010..015, published by CM-016 (2026-12-13); item `barcode` added by CM-060 (2026-12-21); pictures of items by CM-103 (2026-12-26); internal calls and the limit on event streams by CM-141 (2026-12-30). Change only through a backlog task. Consumers: the Check-me client, InventoryService.

Machine-readable form: [`openapi-v2.json`](openapi-v2.json), the document the API serves at `GET /openapi/v2.json`. A test fails when the two differ; regenerate with `CHECKME_UPDATE_OPENAPI=1 dotnet test --filter OpenApiDocumentTests` and commit it with the change to this page.

Stores (sections and layout of a shop) are a separate document type: [stores-v2.md](stores-v2.md).

Base path `/api/v2`. JSON, camelCase; numbers are JSON numbers (`"2"` is not accepted for `2`); absent optional fields are left out of responses (never `null`). Times are UTC ISO-8601. Errors are RFC 7807 problem documents (`application/problem+json`).
With accounts on, the gateway decides who reaches a list ([accounts-v1.md](accounts-v1.md)); this API itself knows no login: a list's GUID is its access secret, for its pictures too. No endpoint lists or searches lists.

## Types

```
List     { id: guid, version: int, items: Item[] }
Item     { id: guid, name: string(1..200), state: "outstanding" | "done",
           quantity?: decimal(>0, max 3 places), unit?: "pcs" | "g" | "kg" | "ml" | "l",
           barcode?: string(8..14 digits), picture?: guid, updatedAt: time }
Change   { changeId: string, version: int, kind: "added" | "renamed" | "stateChanged" | "quantityChanged" | "removed",
           item: Item, at: time }
Op       { opId: guid, type: "add",         itemId: guid, name, quantity?, unit?, barcode? }
       | { opId: guid, type: "rename",      itemId: guid, name }
       | { opId: guid, type: "setState",    itemId: guid, state }
       | { opId: guid, type: "setQuantity", itemId: guid, quantity?, unit? }   // both absent clears
       | { opId: guid, type: "setBarcode",  itemId: guid, barcode? }          // absent clears
       | { opId: guid, type: "setPicture",  itemId: guid, picture?: guid }    // absent clears
       | { opId: guid, type: "remove",      itemId: guid }
OpResult { opId, status: "applied" | "duplicate" | "merged" | "noop" | "rejected", itemId: guid,
           reason?: "name_taken" | "not_found" | "list_full" | "picture_not_found" }
```

`unit` requires `quantity`. `name` is trimmed and must then have 1..200 characters. `changeId` is `"{listId}:{version}"` and never repeats.

`barcode` is a string of 8 to 14 ASCII digits (leading zeros count; not trimmed), anything else is a `400`. The check digit is not verified, and two items of a list may carry the same barcode. Only `add` and `setBarcode` touch it, so a client that does not know the field never clears it.

`picture` names the item's picture, one at most (see Pictures). Only `setPicture` and `remove` touch it, so a client that does not know the field can ignore it and never clears it.

`kind` `quantityChanged` means that quantity, unit, barcode or picture changed; `item` has the new values. There is no separate kind for a barcode or a picture, because consumers written before them reject kinds they do not know.

## Endpoints

| Call | Result |
| --- | --- |
| `POST /lists` body `{ id?: guid }` or none | `201` List (version 0), `Location: /api/v2/lists/{id}`. `400` malformed or empty GUID. `409` if the id exists. |
| `GET /lists/{listId}` | `200` List (removed items are not included). `404`. |
| `POST /lists/{listId}/ops` body `{ ops: Op[] }` (1..100) | `200 { version, results: OpResult[] }`. `400` malformed, `404` unknown list. |
| `GET /lists/{listId}/changes?since={version}` | `200 { version, changes: Change[] }`, ascending, changes with version > since. `400` when `since` is missing or negative. `404` unknown list. `410` when `since` is older than the retained log (reload the list). |
| `GET /lists/{listId}/events` | Server-sent events. On connect and after every change: `event: version`, `data: {"version":N}`. Comment line every 25 s as heartbeat. `404` unknown list. `429` with `Retry-After` when the address has 20 streams of this list open already (rule 14). |
| `PUT /lists/{listId}/pictures/{pictureId}` body: the picture's bytes | `201` stored, `Location`; `200` when the list has this very picture under this ID already (a repeated request). No body. `400` empty GUID. `404` unknown list. `409` with `reason`: `picture_exists` (the ID belongs to another picture of the list) or `pictures_full` (rule 13). `413` over 1 MB (1,048,576 bytes). `415` neither JPEG nor WebP. |
| `GET /lists/{listId}/pictures/{pictureId}` | `200` the bytes as they were sent, `Content-Type: image/jpeg` or `image/webp`. `404` unknown list or picture. |
| `GET /health` (no prefix) | `200` when the database is reachable. Not rate limited. |

A list or picture id that is not a GUID gets the same `404` as an unknown one. No call here deletes a list: that is for the gateway ("Internal calls"). Every `/api/v2` call can also answer `429` (rate limit, with `Retry-After`), and one with a body `413` (over 256 KB; a picture: over 1 MB).

## Pictures

An item gets a picture in two steps: `PUT` the bytes under a new GUID made by the client, then send `setPicture` with that GUID. Both can be repeated safely. Replacing is the same with another GUID; `setPicture` without `picture` removes it. There is no other call to remove one.

- An ID is for one picture and is not used again, so a client loads each picture once and keeps it. Loading counts towards the rate limit: load what is shown, not the whole list at once.
- A picture that no item of the list uses any more is deleted with the op that caused it (`setPicture`, `remove`). Older entries of the change feed may still name it; reading it is then a `404`, which a client shows as "no picture".
- The server keeps the bytes as they are. Making the picture smaller and removing place and camera data is the client's work, before the upload.
- Pictures are answered with `X-Content-Type-Options: nosniff`, `Content-Security-Policy: default-src 'none'; sandbox` and `Cache-Control: no-store`. The type comes from the content; the `Content-Type` of the upload is not looked at.

## Rules

1. Ops in a batch are applied in order, in one transaction. Each op that changes something raises `version` by one and records one Change.
2. An `opId` is applied at most once per list. A repeat returns the stored result with status `duplicate`.
3. `add` with an `itemId` that exists (even removed): `duplicate`, nothing changes.
4. `add` whose trimmed, case-insensitive name equals a live item's name: no new item. If that item is `done` it becomes `outstanding`. A given quantity/unit replaces the existing one, and so does a given barcode; an absent one is kept. One change at most: `stateChanged` when it was reactivated, else `quantityChanged`; none (and no version bump) when nothing differs. Status `merged`, `itemId` = the existing item.
5. `rename` to a name another live item already has: `rejected`, reason `name_taken`.
6. Ops on an unknown or removed item: `rejected`, reason `not_found`. Removal is final; a removed item never returns.
7. An op that would change nothing (e.g. `setState` to the current state): `noop`, no version bump.
8. Concurrent writers are ordered by arrival at the server; the later op wins per field.
9. The change log keeps at least the last 1,000 changes per list (`ChangeLog:MaxChangesPerList`, default 1,000), trimmed on write.
10. Limits: 2,000 live items per list (an `add` that would create one more is `rejected`, reason `list_full`; a merge is still allowed); request body 256 KB, for a picture 1 MB (`413`); rate limit per client IP (`429`). Browser callers need their origin in `Cors:AllowedOrigins`.
11. `setPicture` with a picture the list does not have: `rejected`, reason `picture_not_found`. The result is kept like any other (rule 2): upload the picture again, then send a new op.
12. A removed item has no picture: the `item` of its `removed` change names none. A picture that was uploaded but not given to an item within 24 hours is deleted.
13. The pictures of a list take at most 50 MB together, those not yet given to an item included, so replacing one needs room for both (`Pictures:MaxBytesPerList`, default 52,428,800). With accounts on, the gateway has a limit for all lists of a party too and answers it the same way, `409` with `reason: "pictures_full"` ([accounts-v1.md](accounts-v1.md), "Limits").
14. At most 20 event streams of one list are open at a time from one client IP (`Events:MaxPerClientAndList`); one more is a `429`. Each open tab or app has one, and everybody behind the same router shares the address. A client that is refused goes on with polling and tries again later. A stream counts until it is closed; one whose client is gone without a word is noticed at a heartbeat.

## Internal calls

For the gateway only, which forwards no call to these paths; they are not in `openapi-v2.json`. They need `X-Api-Key` with the key in `Access:ApiKey`: a wrong or missing one is a `401`, and without a configured key all of `/api/internal` is a `404`. Whoever has the key can delete any list whose ID they know. The IDs are in the body, so that they are in no log. With the right key these calls do not count towards the rate limit. A body over 256 KB is a `413`.

| Call | Result |
| --- | --- |
| `POST /api/internal/delete-documents { lists: guid[], stores: guid[], more?: bool }` | `204`: nothing of these lists and stores is left, neither items, changes and ops nor pictures, and their names are in the database's files no more. For the names the whole database file is written anew, during which writers wait, so with many documents every call but the last has `more: true`: its `204` does not cover traces of the names in the files, and the next `204` to a call without `more` covers those of all calls before it. What does not exist counts as deleted. `503` when not everything could be deleted, for example while somebody was reading the database: what could be is, and the call has to be repeated. `400` when `lists` or `stores` is absent. |
| `POST /api/internal/picture-bytes { lists: guid[], except?: { list: guid, picture: guid } }` | `200 { bytes: long }`: what the pictures of these lists take together, counted as in rule 13, without the picture named in `except`. `400` when `lists` is absent. |

A list that was deleted can be created again under its ID by anyone who may create lists; the gateway lets nobody do that with one of a deleted party.
