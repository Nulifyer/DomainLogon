# Testing

## Evidence standard
- Unit tests prove encoding, crypto vectors and path rules. They do not prove interoperability.
- Lab tests, run from an Alpine runtime image, prove interoperability with Samba and with SQL Server on Linux. They do not prove behavior against Windows: Samba has accepted what Windows refuses.
- `Contract/ShareContractTests.cs` is compiled twice, once for `System.IO` on a local folder and once for a share. It proves parity only when both pass.
- A phase closes on lab evidence, not on unit tests alone. A change to sign-in, tickets, SMB or DFS also needs the Windows check.

## Fast checks
```text
dotnet run --project tests/DomainLogon.Tests -c Release     # lab tests skip themselves
```

## Full checks
```text
cd lab
docker compose up -d --build --wait
docker compose run --rm --no-deps --build tests                             # about 6 minutes, with ticket expiry
docker compose run --rm --no-deps --build tests -noColor -trait- Speed=Slow # about 10 seconds
docker compose run --rm --no-deps --build tests-plain                       # plain Alpine image, no SQL
./samples/check.sh                                                # both sample apps
SQL_TAG=2025-latest docker compose up -d --wait sql               # then run the tests again
docker compose down -v
```

## On GitHub
`validate.yml` runs the unit tests on Linux and Windows and the Samba lab on every push to `main`. A `v*` tag runs the same before `publish-nuget.yml` publishes. The Windows check stays a manual one.

## Performance
`lab/bench` measures speed, processor time and memory of one scenario in one process. `lab/bench/run.sh` says how to start it, and `-r` adds network delay. Compare with the results in [reference/findings.md](reference/findings.md#throughput-and-memory).

## Windows check
[lab/windows/README.md](../lab/windows/README.md) sets up a Windows Server guest and runs the same tests against it from Alpine, and inside it. `WindowsAccountTests` runs only there. On another computer joined to a domain, set `DOMAINLOGON_DOMAIN`, `DOMAINLOGON_USERNAME` and `DOMAINLOGON_PASSWORD` to a normal account other than the one running the tests, then run the fast checks.

## Environment
- Docker or rootless Podman with Compose, and the free subnet 10.89.77.0/24. GitHub's runners use Docker.
- Keep `--no-deps` in the test commands. Without it Docker rebuilds the domain controller as well and starts a new domain, and SQL Server then refuses every login.
- Samba's KDC refuses tickets with under two minutes left, so expiry tests need at least 150 seconds.
- The Samba lab and the Windows lab use the same subnet, so run one at a time.
- When a run does not end, add `-longRunning 60` to the runner arguments. It names the tests that take longer. The way to the Windows guest is slower than to Samba, which showed a loop that Samba hid.
- Start from `down -v` before closing a phase. Files left on the shares have hidden a broken test before.
- The host may have a newer .NET than 10. New members of `System.IO.File` then fail `DomainFilesTests` until they are offered or listed as not offered.

## Known gaps
- Windows Server versions before 2025, and a file server or SQL Server that is not also the domain controller.
- Azure Files and NAS devices.
- Trusts between domains, SQL named instances and availability groups.
- arm64 and native AOT.
- The Windows guest was set up step by step while `lab/windows` was written. The finished steps have not been run from the start in one go.
