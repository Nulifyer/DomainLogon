# Status

## Project state
Phase: 6, release
All three packages are built and pass their tests on Alpine and on Windows, against Samba with SQL Server on Linux, and against Windows Server 2025 with SQL Server on Windows. The code is on GitHub; no package is published.

## Current batch
- None.

## In progress
- None.

## Next action
Publish `v1.0.0-rc.1`: the user adds the Trusted Publishing policy on nuget.org, then the publish job runs. After trying the release candidate, the user says when to tag `v1.0.0`.

## Blockers
- None.

## Verification
With the slow ticket-expiry tests unless noted. Skipped tests are for another image or system.

On 2026-12-23, with the transfer window, the sending thread and the single write buffer:
- Alpine against Windows Server 2025: 294 tests, 0 failed, 5 skipped.
- On Windows Server 2025 itself: 294 tests, 0 failed, 5 skipped.
- Alpine against Samba and SQL Server 2022: 294 tests, 0 failed, 7 skipped.
- Plain `runtime:10.0-alpine`, without slow tests: 279 tests, 0 failed, against Windows and against Samba.
- `lab/samples/check.sh`: both sample apps passed.

On 2026-12-22, before those changes:
- .NET 11.0.1 Alpine images against Samba, without slow tests: 249 tests on `-extra` and 239 on plain, 0 failed.
- By hand: on Windows, the process identity and a passed-in account, each for a share, a DFS path, a local file and SQL Server.
- By hand: sign-in failed with `NoDomainController` while the only controller was down, and worked again within 5 seconds of its start.
- By hand, before the Windows check: an app that read a file through a DFS link every 100 ms had 4 failed reads during a file server restart; process identity from a keytab and from a ticket cache on Linux.
