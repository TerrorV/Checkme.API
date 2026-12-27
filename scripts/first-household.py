#!/usr/bin/env python3
"""Gives the inventory from before accounts to a first household (CM-096). `scripts/stack.sh first-household` runs
the steps in this order; Python standard library only.

  first-household.py household URL ORIGIN PARTIES OWNER NAME
      signs OWNER in with test sign-in, finds the household NAME that they own or creates it, prints its ID
  first-household.py state INVENTORY PARTIES PARTY
      prints "given" when the household has INVENTORY already and "needed" when it has nothing yet; fails when
      the household has something else
  first-household.py copy INVENTORY PARTIES PARTY
      copies INVENTORY to PARTIES/<PARTY>.db. InventoryService must be stopped. INVENTORY is only read
  first-household.py verify URL ORIGIN INVENTORY PARTIES PARTY OWNER
      once InventoryService has upgraded the copy: every row is there, the sum of movements is the same, and
      OWNER gets the items through the gateway
  first-household.py list URL ORIGIN CHECKME PARTY OWNER LIST
      registers LIST (its ID or share link) for the household, open to whoever has its link, as it is now

URL is where the gateway is called and ORIGIN the origin it takes changing calls from.
"""
import http.cookiejar
import json
import os
import re
import sqlite3
import sys
import urllib.error
import urllib.parse
import urllib.request

GIVEN = "given-inventory.json"  # in the folder of the inventories, so that a backup and a restore take it along
GUID = re.compile(r"[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}", re.IGNORECASE)
# Not somebody's data: bookkeeping of EF Core and SQLite, a cache, and what the gateway sends again.
NOT_DATA = {"__EFMigrationsHistory", "__EFMigrationsLock", "sqlite_sequence", "CachedProducts", "IntakeLists", "IntakeCursors"}


def fail(message: str) -> "None":
    sys.exit(f"first-household: {message}")


# ---- databases ----

def open_db(path: str) -> sqlite3.Connection:
    if not os.path.isfile(path):
        fail(f"{path} does not exist")
    db = sqlite3.connect(f"file:{urllib.parse.quote(os.path.abspath(path))}?mode=rw", uri=True, timeout=30)
    db.execute("PRAGMA query_only = 1")
    return db


def data_tables(db: sqlite3.Connection) -> list[str]:
    names = [row[0] for row in db.execute("SELECT name FROM sqlite_master WHERE type='table' ORDER BY name")]
    return [name for name in names if name not in NOT_DATA]


def is_empty(path: str) -> bool:
    """No file, or one that InventoryService made and nobody has put anything into."""
    if not os.path.isfile(path):
        return True
    db = open_db(path)
    try:
        return all(db.execute(f'SELECT 1 FROM "{table}" LIMIT 1').fetchone() is None for table in data_tables(db))
    finally:
        db.close()


def fingerprint(path: str) -> dict:
    """Changes with whatever is done to the inventory, but not when InventoryService upgrades the file."""
    db = open_db(path)
    try:
        movements, total, last = db.execute(
            'SELECT COUNT(*), COALESCE(SUM("DeltaMilli"), 0), COALESCE(MAX("Id"), 0) FROM "StockMovements"').fetchone()
        items, updated = db.execute('SELECT COUNT(*), COALESCE(MAX("UpdatedAt"), \'\') FROM "Items"').fetchone()
        locations = db.execute('SELECT COUNT(*) FROM "Locations"').fetchone()[0]
    finally:
        db.close()
    return {"movements": movements, "sumMilli": total, "lastMovement": last, "items": items, "itemsUpdated": updated,
            "locations": locations}


def party_path(folder: str, party: str) -> str:
    return os.path.join(folder, party + ".db")


def read_given(folder: str) -> dict | None:
    """The note about the household that got the inventory; None when there is none, or it has nothing any more."""
    path = os.path.join(folder, GIVEN)
    if not os.path.isfile(path):
        return None
    with open(path, encoding="utf-8") as file:
        given = json.load(file)
    return None if is_empty(party_path(folder, given["party"])) else given


def state(inventory: str, folder: str, party: str) -> str:
    if is_empty(party_path(folder, party)):
        return "needed"
    given = read_given(folder)
    if given is None or given["party"] != party:
        fail(f"the household has an inventory of its own; nothing was changed. {inventory} can only be given to one without")
    if given["inventory"] != fingerprint(inventory):
        fail(f"the household got {inventory} before, and that file has changed since, probably while accounts were off. "
             "Nothing was changed: the household keeps what it has. Enter the difference there by hand")
    return "given"


def copy(inventory: str, folder: str, party: str) -> None:
    if state(inventory, folder, party) == "given":
        return
    target = party_path(folder, party)
    os.makedirs(folder, mode=0o700, exist_ok=True)
    partial = target + ".partial"  # InventoryService looks at *.db only
    for leftover in (partial, partial + "-wal", partial + "-shm", partial + "-journal"):
        if os.path.exists(leftover):
            os.remove(leftover)
    source, copied = open_db(inventory), sqlite3.connect(partial)
    try:
        os.chmod(partial, 0o600)
        source.backup(copied)
        if (result := copied.execute("PRAGMA integrity_check").fetchone()[0]) != "ok":
            fail(f"the copy of {inventory} failed integrity_check: {result}; nothing was changed")
    finally:
        copied.close()  # the last close checkpoints and removes partial-wal / partial-shm
        source.close()
    # The note first: without the file it does not count, and the file without it would look like somebody's own.
    note = os.path.join(folder, GIVEN)
    with open(note + ".partial", "w", encoding="utf-8") as file:
        json.dump({"party": party, "inventory": fingerprint(inventory)}, file)
    os.chmod(note + ".partial", 0o600)
    os.replace(note + ".partial", note)
    # What SQLite kept next to the empty file would be replayed into the copy.
    for suffix in ("-wal", "-shm", "-journal"):
        if os.path.exists(target + suffix):
            os.remove(target + suffix)
    os.replace(partial, target)


def compare(inventory: str, target: str) -> None:
    """Fails unless every row of inventory is in target, by its key, and its movements add up to the same there."""
    before = open_db(inventory)
    try:
        before.execute("ATTACH DATABASE ? AS household", (os.path.abspath(target),))
        rows = 0
        for table in data_tables(before):
            keys = [f'"{column[1]}"' for column in before.execute(f'PRAGMA main.table_info("{table}")') if column[5]]
            same = " AND ".join(f"b.{key} = a.{key}" for key in keys)
            count, missing = before.execute(
                f'SELECT COUNT(*), COALESCE(SUM(NOT EXISTS (SELECT 1 FROM household."{table}" AS a WHERE {same})), 0) '
                f'FROM main."{table}" AS b').fetchone()
            if missing:
                fail(f"{missing} of {count} rows of {table} are not in the household's inventory")
            rows += count
        # Somebody may have used the inventory since the start, so only the movements that were there count.
        count, total = before.execute('SELECT COUNT(*), COALESCE(SUM("DeltaMilli"), 0) FROM main."StockMovements"').fetchone()
        count_after, total_after, differing = before.execute(
            'SELECT COUNT(*), COALESCE(SUM(a."DeltaMilli"), 0), '
            'COALESCE(SUM(a."ItemId" <> b."ItemId" OR a."DeltaMilli" <> b."DeltaMilli"), 0) '
            'FROM main."StockMovements" AS b JOIN household."StockMovements" AS a ON a."Id" = b."Id"').fetchone()
    finally:
        before.close()
    print(f"movements before: {count}, sum {total / 1000:g}; after: {count_after}, sum {total_after / 1000:g}; "
          f"all {rows} rows are there")
    if (count, total) != (count_after, total_after) or differing:
        fail("the movements are not the same")


# ---- gateway ----

class Gateway:
    """The gateway as one person's browser sees it. Leaving the block signs out."""

    def __init__(self, url: str, origin: str, owner: str):
        self._url, self._origin = url.rstrip("/"), origin
        no_redirect = type("NoRedirect", (urllib.request.HTTPRedirectHandler,), {"redirect_request": lambda *_: None})
        self._opener = urllib.request.build_opener(
            urllib.request.ProxyHandler({}), no_redirect, urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
        form = urllib.parse.urlencode({"name": owner, "returnUrl": "/"}).encode()
        status, _ = self._send("POST", "/accounts/v1/signin/test", form, "application/x-www-form-urlencoded")
        if status != 303:
            fail(f"signing {owner!r} in was answered with {status}")

    def __enter__(self) -> "Gateway":
        return self

    def __exit__(self, *_: object) -> None:
        self.call("POST", "/accounts/v1/signout", {})

    def _send(self, method: str, path: str, body: bytes | None, content_type: str) -> tuple[int, bytes]:
        request = urllib.request.Request(self._url + path, data=body, method=method, headers={"Origin": self._origin})
        if body is not None:
            request.add_header("Content-Type", content_type)
        try:
            with self._opener.open(request, timeout=60) as response:
                return response.status, response.read()
        except urllib.error.HTTPError as error:
            return error.code, error.read()
        except urllib.error.URLError as error:
            fail(f"{self._url} does not answer: {error.reason}")

    def call(self, method: str, path: str, body: object = None) -> tuple[int, object]:
        status, text = self._send(method, path, None if body is None else json.dumps(body).encode(), "application/json")
        return status, json.loads(text) if text else None

    def get(self, path: str) -> object:
        status, body = self.call("GET", path)
        if status != 200:
            fail(f"GET {path.split('?')[0]} was answered with {status}")
        return body


def household(url: str, origin: str, folder: str, owner: str, name: str) -> str:
    name = name.strip()
    given = read_given(folder)
    with Gateway(url, origin, owner) as gateway:
        mine = [party for party in gateway.get("/accounts/v1/me")["parties"] if party["name"] == name]
        if len(mine) > 1:
            fail(f"{owner!r} belongs to {len(mine)} households called {name!r}; rename the others first")
        if given is not None and [party["id"] for party in mine] != [given["party"]]:
            fail(f"the inventory was given to a household before, and it is not one of {owner!r} called {name!r}; nothing was changed")
        if mine:
            if mine[0]["role"] != "owner":
                fail(f"{owner!r} is a member of {name!r} and not its owner; nothing was changed")
            return mine[0]["id"]
        status, party = gateway.call("POST", "/accounts/v1/parties", {"name": name})
        if status != 201:
            fail(f"creating the household was answered with {status}: {party}")
        return party["id"]


def verify(url: str, origin: str, inventory: str, folder: str, party: str, owner: str) -> None:
    # The first answer comes when InventoryService has upgraded the file.
    with Gateway(url, origin, owner) as gateway:
        shown = {item["id"] for item in gateway.get(f"/parties/{party}/inventory/api/Items")}
    compare(inventory, party_path(folder, party))
    db = open_db(inventory)
    try:
        items = {row[0] for row in db.execute('SELECT "Id" FROM "Items"')}
    finally:
        db.close()
    if not items <= shown:
        fail(f"the household is shown {len(shown)} items and not all of the {len(items)} there were")
    print(f"the household is shown all {len(items)} items")


def give_list(url: str, origin: str, checkme: str, party: str, owner: str, given: str) -> None:
    ids = GUID.findall(given)
    if len(ids) != 1:
        fail("the list must be an ID or a share link")
    list_id = ids[0].lower()
    try:
        # Straight from Checkme.API: the gateway would ask who we are first.
        urllib.request.build_opener(urllib.request.ProxyHandler({})).open(f"{checkme}/api/v2/lists/{list_id}", timeout=30).close()
    except urllib.error.HTTPError as error:
        fail(f"Checkme.API answered {error.code} for that list")
    path = f"/accounts/v1/parties/{party}/documents"
    with Gateway(url, origin, owner) as gateway:
        for document in gateway.get(path):
            if document["id"] == list_id:
                print(f"the household has the list already{', but it was ended' if document['ended'] else ''}; left as it is")
                return
        # Lists have no name before this. As the app offers it for a list with a link: those who have the link keep it.
        # Whether ticks go to the inventory is for the household to choose.
        status, answer = gateway.call("PUT", f"{path}/{list_id}", {
            "kind": "list", "name": "Shopping list", "access": "link", "feedsInventory": False})
        if status == 409:
            fail("the list belongs to another household; it was not changed")
        if status != 201:
            fail(f"registering the list was answered with {status}: {answer}")
    print("the household has the list")


def main(argv: list[str]) -> int:
    match argv[1:]:
        case ["household", url, origin, folder, owner, name]:
            print(household(url, origin, folder, owner, name))
        case ["state", inventory, folder, party]:
            print(state(inventory, folder, party))
        case ["copy", inventory, folder, party]:
            copy(inventory, folder, party)
        case ["verify", url, origin, inventory, folder, party, owner]:
            verify(url, origin, inventory, folder, party, owner)
        case ["list", url, origin, checkme, party, owner, given]:
            give_list(url, origin, checkme, party, owner, given)
        case _:
            print(__doc__, file=sys.stderr)
            return 2
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
