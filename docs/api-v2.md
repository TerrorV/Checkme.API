# Checkme API v2 - contract

Status: specified 2026-12-12 (PLAN.md decisions D2-D7); built by CM-010..016. Change only through a backlog task. Consumers: the Check-me client, InventoryService.

Base path `/api/v2`. JSON, camelCase. Times are UTC ISO-8601. Errors are RFC 7807 problem documents.
There is no login. A list's GUID is its access secret. No endpoint lists or searches lists.

## Types

```
List     { id: guid, version: int, items: Item[] }
Item     { id: guid, name: string(1..200), state: "outstanding" | "done",
           quantity?: decimal(>0, max 3 places), unit?: "pcs" | "g" | "kg" | "ml" | "l", updatedAt: time }
Change   { changeId: string, version: int, kind: "added" | "renamed" | "stateChanged" | "quantityChanged" | "removed",
           item: Item, at: time }
Op       { opId: guid, type: "add",         itemId: guid, name, quantity?, unit? }
       | { opId: guid, type: "rename",      itemId: guid, name }
       | { opId: guid, type: "setState",    itemId: guid, state }
       | { opId: guid, type: "setQuantity", itemId: guid, quantity?, unit? }   // both absent clears
       | { opId: guid, type: "remove",      itemId: guid }
OpResult { opId, status: "applied" | "duplicate" | "merged" | "noop" | "rejected", itemId: guid, reason?: string }
```

`unit` requires `quantity`. `changeId` is `"{listId}:{version}"` and never repeats.

## Endpoints

| Call | Result |
| --- | --- |
| `POST /lists` body `{ id?: guid }` | `201` List (version 0). `409` if the id exists. |
| `GET /lists/{listId}` | `200` List (removed items are not included). `404`. |
| `POST /lists/{listId}/ops` body `{ ops: Op[] }` (1..100) | `200 { version, results: OpResult[] }`. `400` malformed, `404` unknown list. |
| `GET /lists/{listId}/changes?since={version}` | `200 { version, changes: Change[] }`, ascending, changes with version > since. `410` when `since` is older than the retained log. |
| `GET /lists/{listId}/events` | Server-sent events. On connect and after every change: `event: version`, `data: {"version":N}`. Comment line every 25 s as heartbeat. |
| `GET /health` (no prefix) | `200` when the database is reachable. |

## Rules

1. Ops in a batch are applied in order, in one transaction. Each op that changes something raises `version` by one and records one Change.
2. An `opId` is applied at most once per list. A repeat returns the stored result with status `duplicate`.
3. `add` with an `itemId` that exists (even removed): `duplicate`, nothing changes.
4. `add` whose trimmed, case-insensitive name equals a live item's name: no new item. If that item is `done` it becomes `outstanding` (one `stateChanged`). A given quantity/unit replaces the existing one. Status `merged`, `itemId` = the existing item.
5. `rename` to a name another live item already has: `rejected`, reason `name_taken`.
6. Ops on an unknown or removed item: `rejected`, reason `not_found`. Removal is final; a removed item never returns.
7. An op that would change nothing (e.g. `setState` to the current state): `noop`, no version bump.
8. Concurrent writers are ordered by arrival at the server; the later op wins per field.
9. The change log keeps at least the last 1,000 changes per list.
10. Limits: 2,000 live items per list; request body 256 KB; rate limit per client IP.
