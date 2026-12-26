# Checkme API v2 - contract

Status: specified 2026-12-12 (PLAN.md decisions D2-D7); built by CM-010..015, published by CM-016 (2026-12-13); item `barcode` added by CM-060 (2026-12-21). Change only through a backlog task. Consumers: the Check-me client, InventoryService.

Machine-readable form: [`openapi-v2.json`](openapi-v2.json), the document the API serves at `GET /openapi/v2.json`. A test fails when the two differ; regenerate with `CHECKME_UPDATE_OPENAPI=1 dotnet test --filter OpenApiDocumentTests` and commit it with the change to this page.

Stores (sections and layout of a shop) are a separate document type: [stores-v2.md](stores-v2.md).

Base path `/api/v2`. JSON, camelCase; numbers are JSON numbers (`"2"` is not accepted for `2`); absent optional fields are left out of responses (never `null`). Times are UTC ISO-8601. Errors are RFC 7807 problem documents (`application/problem+json`).
With accounts on, the gateway decides who reaches a list ([accounts-v1.md](accounts-v1.md)); this API itself knows no login: a list's GUID is its access secret. No endpoint lists or searches lists.

## Types

```
List     { id: guid, version: int, items: Item[] }
Item     { id: guid, name: string(1..200), state: "outstanding" | "done",
           quantity?: decimal(>0, max 3 places), unit?: "pcs" | "g" | "kg" | "ml" | "l",
           barcode?: string(8..14 digits), updatedAt: time }
Change   { changeId: string, version: int, kind: "added" | "renamed" | "stateChanged" | "quantityChanged" | "removed",
           item: Item, at: time }
Op       { opId: guid, type: "add",         itemId: guid, name, quantity?, unit?, barcode? }
       | { opId: guid, type: "rename",      itemId: guid, name }
       | { opId: guid, type: "setState",    itemId: guid, state }
       | { opId: guid, type: "setQuantity", itemId: guid, quantity?, unit? }   // both absent clears
       | { opId: guid, type: "setBarcode",  itemId: guid, barcode? }          // absent clears
       | { opId: guid, type: "remove",      itemId: guid }
OpResult { opId, status: "applied" | "duplicate" | "merged" | "noop" | "rejected", itemId: guid,
           reason?: "name_taken" | "not_found" | "list_full" }
```

`unit` requires `quantity`. `name` is trimmed and must then have 1..200 characters. `changeId` is `"{listId}:{version}"` and never repeats.

`barcode` is a string of 8 to 14 ASCII digits (leading zeros count; not trimmed), anything else is a `400`. The check digit is not verified, and two items of a list may carry the same barcode. Only `add` and `setBarcode` touch it, so a client that does not know the field never clears it.

`kind` `quantityChanged` means that quantity, unit or barcode changed; `item` has the new values. There is no separate kind for a barcode, because consumers written before it reject kinds they do not know.

## Endpoints

| Call | Result |
| --- | --- |
| `POST /lists` body `{ id?: guid }` or none | `201` List (version 0), `Location: /api/v2/lists/{id}`. `400` malformed or empty GUID. `409` if the id exists. |
| `GET /lists/{listId}` | `200` List (removed items are not included). `404`. |
| `POST /lists/{listId}/ops` body `{ ops: Op[] }` (1..100) | `200 { version, results: OpResult[] }`. `400` malformed, `404` unknown list. |
| `GET /lists/{listId}/changes?since={version}` | `200 { version, changes: Change[] }`, ascending, changes with version > since. `400` when `since` is missing or negative. `404` unknown list. `410` when `since` is older than the retained log (reload the list). |
| `GET /lists/{listId}/events` | Server-sent events. On connect and after every change: `event: version`, `data: {"version":N}`. Comment line every 25 s as heartbeat. `404` unknown list. |
| `GET /health` (no prefix) | `200` when the database is reachable. Not rate limited. |

A list id that is not a GUID gets the same `404` as an unknown list. Every `/api/v2` call can also answer `429` (rate limit, with `Retry-After`), and one with a body `413` (over 256 KB).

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
10. Limits: 2,000 live items per list (an `add` that would create one more is `rejected`, reason `list_full`; a merge is still allowed); request body 256 KB (`413`); rate limit per client IP (`429`). Browser callers need their origin in `Cors:AllowedOrigins`.
