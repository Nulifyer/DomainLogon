# Testing

## Evidence standard
- Unit tests prove encoding, crypto vectors and path rules. They do not prove interoperability.
- Lab tests, run from an Alpine runtime image, prove interoperability with Samba and with SQL Server on Linux. They do not prove behavior against Windows servers or a Windows domain controller.
- `Contract/ShareContractTests.cs` is compiled twice, once for `System.IO` on a local folder and once for a share. It proves parity only when both pass.
- A phase closes on lab evidence, not on unit tests alone.

## Fast checks
```text
dotnet run --project tests/Nulifyer.Kerberos.Tests -c Release     # lab tests skip themselves
```

## Full checks
```text
cd lab
docker compose up -d --build --wait
docker compose run --rm --build tests                             # about 6 minutes, with ticket expiry
docker compose run --rm --build tests -noColor -trait- Speed=Slow # about 10 seconds
docker compose run --rm --build tests-plain                       # plain Alpine image, no SQL
./samples/check.sh                                                # both sample apps
SQL_TAG=2025-latest docker compose up -d --wait sql               # then run the tests again
docker compose down -v
```

## Environment
- Docker or rootless Podman with Compose, and the free subnet 10.89.77.0/24. Only rootless Podman has been tried.
- Samba's KDC refuses tickets with under two minutes left, so expiry tests need at least 150 seconds.
- Start from `down -v` before closing a phase. Files left on the shares have hidden a broken test before.
- The host may have a newer .NET than 10. New members of `System.IO.File` then fail `SmbApiTests` until they are offered or listed as not offered.

## Known gaps
- Windows Server, a Windows KDC, the packages on Windows, Azure Files and NAS devices.
- Domain-based DFS namespaces other than `sysvol`, cross-realm trusts, SQL named instances, availability groups and Extended Protection.
- arm64 and native AOT.
