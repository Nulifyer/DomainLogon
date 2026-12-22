# Testing

## Evidence standard
- Unit tests prove encoding, crypto vectors and path rules. They do not prove interoperability.
- Lab tests, run from an Alpine runtime image, prove interoperability with Samba and with SQL Server on Linux. They do not prove behavior against Windows servers or a Windows domain controller.
- Contract tests prove `System.IO` parity only when the same test passes against both targets.
- A phase closes on lab evidence, not on unit tests alone.

## Fast checks
```text
No package code yet.
```

## Full checks
```text
cd lab
docker compose up -d --build --wait
docker compose run --rm --build probe            # about 5 seconds
docker compose run --rm probe expiry             # about 3 minutes, ticket expiry
SQL_TAG=2025-latest docker compose up -d --wait sql
PROBE_TARGET=stock docker compose run --rm --build probe
docker compose down -v
```
Expected failures: "sql baseline, no provider" always, every `sql` step on `stock`, and in `expiry` the open SMB session and the new SQL connection. The last two are what phases 1 and 2 must fix.

## Environment
- Docker or rootless Podman with Compose, and the free subnet 10.89.77.0/24. Only rootless Podman has been tried.
- Samba's KDC refuses tickets with under two minutes left, so expiry tests need at least 150 seconds.

## Known gaps
- Windows Server, a Windows KDC, Azure Files and NAS devices.
- DFS, cross-realm trusts, SQL named instances, availability groups and Extended Protection.
- arm64 and native AOT.
- The MVC and single-file app checks were throwaway; phase 1 adds them to the lab.
