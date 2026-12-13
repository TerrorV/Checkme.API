# Verify CM-017 - sent back

Commit reviewed: cb60c2c `feat(CM-017): request logging, writable-database health check, config reference`.

## What passed
- `./scripts/check.sh` exit 0 (41 BL, 20 DAL, 76 API tests).
- AC test `OperabilityTests.Health_is_503_when_the_database_path_is_unwritable` asserts 503 `Unhealthy` for a read-only file and a read-only directory. With the previous `SELECT 1` health check restored, the `file` case fails, so the test does catch the old behaviour.
- Request logging: ran the Release build as `Production` from its output folder. Console output is JSON lines; 10 `Checkme.API.Requests` entries with Method/Route template/StatusCode/ElapsedMs/TraceId; no occurrence of the list ID, an item name or a query-string value in the whole log.
- README has a configuration table covering every key in appsettings*.json plus `Events:HeartbeatInterval`.

## Finding 1: README and health-check comment name the wrong SQLite journal files
- **What:** The configuration reference says the process needs directory write access because "SQLite creates `checkme.db-journal` next to it". `Checkme.API/DatabaseHealthCheck.cs` (class summary) also says the probe makes "the rollback journal" be created next to the database. The database runs in **WAL mode**: EF Core sets `PRAGMA journal_mode = 'wal'` when it creates the database, and that mode is stored in the file. SQLite therefore creates `checkme.db-wal` and `checkme.db-shm`, not `checkme.db-journal`.
- **Where:** `README.md` line 31 (row `ConnectionStrings:Checkme`); `Checkme.API/DatabaseHealthCheck.cs` doc comment.
- **Reproduce:** run the app against a new database (`ConnectionStrings__Checkme="Data Source=/some/dir/c.db"`), create a list, then `ls /some/dir` shows `c.db`, `c.db-shm` and `c.db-wal`; `python3 -c "import sqlite3;print(sqlite3.connect('/some/dir/c.db').execute('pragma journal_mode').fetchone())"` prints `('wal',)`.
- **Why it matters:** the task asks for a configuration reference that operators use. With WAL, committed data can sit in `checkme.db-wal` until a checkpoint, so an operator who believes there is only a rollback journal may back up or copy `checkme.db` alone and lose recent writes.
- **What the AC requires:** the README configuration reference must be accurate. Name the `-wal`/`-shm` files, preferably with a short note that a backup must include them or use a checkpoint / `VACUUM INTO` / SQLite backup API. Fix the doc comment to match.

## Note (not a finding)
With connection pooling on (the production default), the pooled connection keeps its open handles and `-wal`/`-shm`. Making the file or directory read-only while the app runs leaves both writes and `/health` at 200, so the two stay consistent. The AC test uses `Pooling=False`, which is what makes the probe open a new connection. That is fine for the AC; one sentence in the README Operations section saying `/health` reflects what the open connection can do would help.
