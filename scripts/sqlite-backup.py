#!/usr/bin/env python3
"""Online SQLite backup and checks for the local stack (CM-051). Python standard library only.

  sqlite-backup.py backup SOURCE DEST   consistent copy of a live database (SQLite backup API),
                                        safe while the app writes; DEST is written atomically
  sqlite-backup.py check  DATABASE      integrity_check plus row counts per table
  sqlite-backup.py pictures DATABASE FOLDER DEST
                                        copies from FOLDER into the new folder DEST the pictures that
                                        DATABASE, a copy of checkme.db, knows of (CM-103)
  sqlite-backup.py parties DATABASE FOLDER DEST
                                        copies, like backup, from FOLDER into the new folder DEST the
                                        inventories of the households that DATABASE, a copy of accounts.db,
                                        knows of (CM-096)

The backup API copies the committed state including pages still in SOURCE's -wal file, so the
copy is one self-contained file (no -wal/-shm). It keeps SOURCE's journal mode (WAL for both
APIs), so a restored file behaves like the original.
"""
import os
import shutil
import sqlite3
import sys

GIVEN = "given-inventory.json"  # first-household.py's note, which belongs to the folder it is in


def connect_existing(path: str) -> sqlite3.Connection:
    if not os.path.isfile(path):
        sys.exit(f"sqlite-backup: {path} does not exist")
    # mode=rw: never create an empty database by accident.
    return sqlite3.connect(f"file:{os.path.abspath(path)}?mode=rw", uri=True, timeout=30)


def check(path: str) -> bool:
    db = connect_existing(path)
    try:
        result = db.execute("PRAGMA integrity_check").fetchone()[0]
        tables = [row[0] for row in db.execute(
            "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name")]
        counts = " ".join(
            "%s=%d" % (t, db.execute('SELECT COUNT(*) FROM "%s"' % t.replace('"', '""')).fetchone()[0]) for t in tables)
        mode = db.execute("PRAGMA journal_mode").fetchone()[0]
    finally:
        db.close()
    print(f"{path}: integrity={result} journal_mode={mode} {counts}")
    return result == "ok"


def backup(source: str, dest: str) -> None:
    os.makedirs(os.path.dirname(os.path.abspath(dest)), exist_ok=True)
    partial = dest + ".partial"
    for leftover in (partial, partial + "-wal", partial + "-shm", partial + "-journal"):
        if os.path.exists(leftover):
            os.remove(leftover)
    src = connect_existing(source)
    dst = sqlite3.connect(partial)
    try:
        src.backup(dst)
        result = dst.execute("PRAGMA integrity_check").fetchone()[0]
        if result != "ok":
            sys.exit(f"sqlite-backup: copy of {source} failed integrity_check: {result}")
    finally:
        dst.close()  # the last close checkpoints and removes partial-wal / partial-shm
        src.close()
    os.replace(partial, dest)
    os.chmod(dest, 0o600)


def pictures(database: str, folder: str, dest: str) -> None:
    db = connect_existing(database)
    try:
        known = db.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name='pictures'").fetchone()
        rows = db.execute("SELECT file, size FROM pictures").fetchall() if known else []
    finally:
        db.close()
    os.makedirs(dest, mode=0o700)  # fails when it exists
    missing = 0
    for file, size in rows:
        name = file.replace("-", "").lower()  # PictureFiles.PathOf
        target = os.path.join(dest, name)
        try:
            shutil.copyfile(os.path.join(folder, name), target)
        except FileNotFoundError:
            missing += 1
            continue
        os.chmod(target, 0o600)
        if os.path.getsize(target) != size:
            os.remove(target)
            missing += 1
    print(f"{dest}: pictures={len(rows) - missing} missing={missing}")
    if missing:
        print(f"sqlite-backup: {missing} pictures are not in {folder}: deleted after {database} was copied, or lost",
              file=sys.stderr)


def parties(database: str, folder: str, dest: str) -> bool:
    db = connect_existing(database)
    try:
        ids = [row[0].lower() for row in db.execute("SELECT id FROM parties ORDER BY id")]
    finally:
        db.close()
    os.makedirs(dest, mode=0o700)  # fails when it exists
    # Only households that are in the copy of accounts.db: the file of a deleted one must not come back.
    copied = unused = failed = 0
    for party in ids:
        source, copy = (os.path.join(place, party + ".db") for place in (folder, dest))
        if not os.path.isfile(source):
            unused += 1
            continue
        try:
            backup(source, copy)
            copied += 1
        except (SystemExit, sqlite3.Error) as error:
            # One that is damaged must not keep the others from being copied.
            print(f"sqlite-backup: {source} was not copied: {error}", file=sys.stderr)
            failed += 1
            if os.path.exists(copy + ".partial"):
                os.remove(copy + ".partial")
    given = os.path.join(folder, GIVEN)
    if os.path.isfile(given):
        shutil.copy(given, dest)
    print(f"{dest}: households={len(ids)} inventories={copied} without_inventory={unused} failed={failed}")
    return failed == 0


def main(argv: list[str]) -> int:
    if len(argv) == 4 and argv[1] == "backup":
        backup(argv[2], argv[3])
        return 0 if check(argv[3]) else 1
    if len(argv) == 3 and argv[1] == "check":
        return 0 if check(argv[2]) else 1
    if len(argv) == 5 and argv[1] == "pictures":
        pictures(argv[2], argv[3], argv[4])
        return 0
    if len(argv) == 5 and argv[1] == "parties":
        return 0 if parties(argv[2], argv[3], argv[4]) else 1
    print(__doc__, file=sys.stderr)
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv))
