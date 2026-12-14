#!/usr/bin/env python3
"""Online SQLite backup and checks for the local stack (CM-051). Python standard library only.

  sqlite-backup.py backup SOURCE DEST   consistent copy of a live database (SQLite backup API),
                                        safe while the app writes; DEST is written atomically
  sqlite-backup.py check  DATABASE      integrity_check plus row counts per table

The backup API copies the committed state including pages still in SOURCE's -wal file, so the
copy is one self-contained file (no -wal/-shm). It keeps SOURCE's journal mode (WAL for both
APIs), so a restored file behaves like the original.
"""
import os
import sqlite3
import sys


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


def main(argv: list[str]) -> int:
    if len(argv) == 4 and argv[1] == "backup":
        backup(argv[2], argv[3])
        return 0 if check(argv[3]) else 1
    if len(argv) == 3 and argv[1] == "check":
        return 0 if check(argv[2]) else 1
    print(__doc__, file=sys.stderr)
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv))
