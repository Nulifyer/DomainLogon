# Status

## Project state
Phase: 1, core and SQL
The compose lab works from a cold start. A probe signs in to SQL Server 2022 and 2025 and to signed and encrypted SMB 3.1.1 shares from Alpine runtime images. An MVC app and a single-file job also work with stand-in code. No package code exists.

## Current batch
Phase 1.

## In progress
- None.

## Next action
Build `Nulifyer.Kerberos` and `Nulifyer.Kerberos.Sql` as `reference/design.md` describes, and add lab tests for both.

## Blockers
- None known.

## Verification
- `lab/`: the probe results in [reference/findings.md](reference/findings.md), run 2026-12-22.
