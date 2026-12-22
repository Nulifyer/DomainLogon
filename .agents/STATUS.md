# Status

## Project state
Phase: 6, release
All three packages are built and pass their tests on Alpine and on Windows, against Samba with SQL Server on Linux, and against Windows Server 2025 with SQL Server on Windows. Nothing is pushed or published.

## Current batch
- None.

## In progress
- None.

## Next action
The user decides whether and when to release 1.0, and adds the licence and credits they want.

## Blockers
- None.

## Verification
All on 2026-12-22, with the slow ticket-expiry tests unless noted. Skipped tests are for another image or system.
- Alpine against Windows Server 2025: 253 tests, 1 failed, 5 skipped. The failure was a fault in the new test of a silent controller, since fixed; it passed in every later run.
- On Windows Server 2025 itself: 253 tests, 0 failed, 5 skipped.
- Alpine against Samba and SQL Server 2022: 253 tests, 0 failed, 7 skipped.
- Plain `runtime:10.0-alpine`, without slow tests: 239 tests, 0 failed, against Windows and against Samba.
- .NET 11.0.1 Alpine images against Samba, without slow tests: 249 tests on `-extra` and 239 on plain, 0 failed.
- `lab/samples/check.sh`: both sample apps passed.
- By hand: on Windows, the process identity and a passed-in account, each for a share, a DFS path, a local file and SQL Server.
- By hand: sign-in failed with `NoDomainController` while the only controller was down, and worked again within 5 seconds of its start.
- By hand, before the Windows check: an app that read a file through a DFS link every 100 ms had 4 failed reads during a file server restart; process identity from a keytab and from a ticket cache on Linux.
