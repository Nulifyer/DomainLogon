# Status

## Project state
Phase: 5, Windows check
All three packages are built and pass the lab on Alpine images against Samba and SQL Server on Linux. Nothing has run against Windows, or on Windows, including the code that opens local files as the account there. Nothing is pushed or published.

## Current batch
- None.

## In progress
- None.

## Next action
Get the user's agreement on where the Windows check runs: a Windows Server virtual machine, or their own domain. Ask before creating one.

## Blockers
- Phase 5 needs a Windows Server domain.

## Verification
All on 2026-12-22:
- Complete suite on `runtime:10.0-alpine-extra` with SQL Server 2022: 248 tests, 0 failed, 5 skipped (1 for the plain image, 4 for Windows). Before the rename it also passed with SQL Server 2025.
- Quick tests on plain `runtime:10.0-alpine`: 234 tests, 0 failed, 4 skipped for Windows.
- `lab/samples/check.sh`: both sample apps passed, twice on one lab.
- By hand: an app that read a file through a DFS link every 100 ms had 4 failed reads during a file server restart, and none during a domain controller restart.
- By hand: process identity from a keytab and from a ticket cache, for a share and for SQL Server.
