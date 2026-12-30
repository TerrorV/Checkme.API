# Verification of CM-143: sent back (2026-12-30)

Code: Checkme.API `914a8f8`. One finding, in a test. No fault was found in the product code.

## 1. `check.sh` fails in most runs, because of a new test (blocking)

**What:** `./scripts/check.sh` ended with exit 1 in 3 of 4 runs, each time only because of
`TracesTests.What_a_stopped_gateway_left_the_next_one_removes`:

    Assert.Contains() Failure: Sub-string not found
    Not found: "Gone Anna"
    at ... Checkme.Gateway.Tests/TracesTests.cs:line 229

`TracesTests` run without the other classes passed 8 of 8 times.

**Where:** `Checkme.Gateway.Tests/TracesTests.cs:222-229`. After the first gateway has stopped and the reader is closed, the
test expects the name to be in the files still. That holds only while some other connection to the database is open: when the
last one closes, SQLite moves the log into the file (already written anew by `VACUUM`) and deletes the log, and the name is gone. The
only others are the stopped gateway's pooled connections, and `SqliteConnection.ClearAllPools()` closes those of the whole
process. `AccountsHost.Dispose` (`AccountsHost.cs:142`) and three other test classes call it, and test classes run in parallel.

**Reproduce:** add `SqliteConnection.ClearAllPools();` after `await _host.StopAsync();` (line 226) and run only this test: it
fails at the same assertion.

**Required:** `./scripts/check.sh` must exit 0 (AGENTS.md), reliably.

**Towards a fix:** the test can hold a connection of its own that no pool has, idle (one finished `SELECT`, no transaction),
from before the deletion until the end. Tried in a copy, with the `ClearAllPools()` above left in: passed 3 of 3 times. Run `check.sh`
several times afterwards; one green run says little here.

## Checked and fine

- All other tests, in all 4 runs of `check.sh`.
- The main AC test (5 seeds) looks for the deleted names and the token hashes in the bytes of `accounts.db`, `-wal` and `-shm`,
  with four others signing in and writing, both services down at first, and compares what the other parties have. It passed in every run.
  Without emptying the log all 5 seeds fail. Without `VACUUM` 4 of 5 failed (seed 3 passed; the commit message says all 5), which is enough.
- The gateway as a process: a party and an account created and deleted. The names were in `accounts.db-wal` before, in none of
  the files after, nor after the gateway had stopped. (No document was registered in this run; the AC test covers those.)
- Read: the note is written in the transaction of the deletion; the call does not wait for the removal; it is retried up to once a
  minute and at the next start; the rows kept for the services hold no names; `DocumentEraser` does what it did; accounts-v1.md
  ("What Checkme.API gets", "Deleted means") and README say what is removed when.
- No secrets, database files or build output in the commit.
