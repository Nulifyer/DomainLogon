# Decisions

All of these were agreed by the user on the date they carry. Evidence for each is in `reference/findings.md`.

## Binding decisions
- 2026-12-22-libraries: Kerberos.NET inside the core and Microsoft.Data.SqlClient for SQL, with our own SMB client; the only existing C# SMB client is synchronous and does not handle expired sessions (rejected: SMBLibrary, writing Kerberos or TDS ourselves). Evidence: reference/findings.md.
- 2026-12-22-runtime-image: Apps that use SQL run on `runtime:10.0-alpine-extra` or `aspnet:10.0-alpine-extra`; SqlClient refuses to run without ICU. Evidence: reference/findings.md. Revisit when: SqlClient supports globalization-invariant mode.
- 2026-12-22-windows-process-identity: On Windows the process identity goes through `System.IO` and SqlClient's own sign-in; that keeps Windows' DFS, caching and managed accounts (rejected: our SMB client there too). Evidence: reference/design.md.
- 2026-12-22-linux-process-identity: On Linux the process identity is the `KRB5_CLIENT_KTNAME` keytab, then the `KRB5CCNAME` ticket cache file, then an error naming both. Evidence: reference/design.md.
- 2026-12-22-service-account: A service account username and password is the main sign-in; keytabs are optional. Evidence: samples/.
- 2026-12-22-two-entry-points: Files offer both `DomainFileSystem` (context passed in) and static `DomainFile` inside `using (kerberos.Use())`; SQL is always passed the context, because its pool opens connections at any time. Evidence: samples/.
- 2026-12-22-framework: `net10.0` only, confirmed by the user: container apps choose their runtime, and later .NET versions load it (rejected for now: `net8.0`, `netstandard2.0`, and `net11.0`, which would add nothing). Evidence: reference/findings.md. Revisit when: an app that cannot move to .NET 10 needs the packages, or we want an API that only a later version has.
- 2026-12-22-delivery: Local git repository, one or more commits per verified phase, nothing pushed or published until the user asks. Evidence: PLAN.md.
- 2026-12-22-smb-signing: Shares are signed with AES-CMAC only, never AES-GMAC, which Samba refuses; every SMB 3 server supports CMAC. Evidence: reference/findings.md.
- 2026-12-22-sync-calls: Synchronous calls block at each wait on the caller's own thread (`Blocking`), and each connection has one thread that receives and one that sends. Callers share no lock across a wait: an asynchronous caller that got one needed a free thread while synchronous callers held them all, and 256 downloads of 1 MiB took 33 seconds. Whoever grants credit also starts the waiting request. Evidence: src/DomainLogon/Blocking.cs, reference/transfer-window.md.
- 2026-12-22-dfs-delete: A recursive delete stops at a DFS link instead of emptying the share behind it. Evidence: tests/DomainLogon.Tests/Lab/DfsTests.cs.
- 2026-12-23-name: The packages are `DomainLogon`, `DomainLogon.Sql` and `DomainLogon.Files`, and the file types start with `Domain`, chosen by the user; it is Windows' own word for this, and all three were unused on nuget.org (rejected: DomainPass, which reads as "domain password"; DomainIdentity, DomainAccess, Kerbside, Kerbridge, Domainless, DomainLinqer, Nulifyer.Kerberos.*). Evidence: README.md.
- 2026-12-22-local-identity: On Windows our file types open local paths as the context's account by default, and plain `File` stays the process account; `LocalFilesAsProcess` turns it off, confirmed by the user (rejected: falling back to the process account when Windows refuses the logon). Evidence: src/DomainLogon/WindowsLogon.cs.
- 2026-12-22-account-name-type: Password sign-in sends the account as an enterprise name (`NT_ENTERPRISE`); Kerberos.NET adds the domain to the name, and Windows answers "unknown account" for any other type, while Samba accepts it. Evidence: reference/findings.md.
- 2026-12-22-kdc-transport: Our own `KdcTransport` opens one connection for each request; Kerberos.NET's reuses connections that Windows has closed, waits 10 seconds and reports a cancellation. Evidence: src/DomainLogon/KdcTransport.cs. Revisit when: Kerberos.NET checks a pooled connection before using it.
- 2026-12-22-extended-protection: SQL Server with Extended Protection "Required" is not supported for passed-in accounts, and the README says so; `SspiContextProvider` gets no channel binding. Evidence: reference/findings.md. Revisit when: SqlClient passes it.
- 2026-12-23-transfer-window: Buffers of file streams follow the network between 256 KiB and `MaxFileBufferSize`, within `MaxTotalFileBufferSize` for all files of a context, confirmed by the user; both are in `KerberosOptions`, and the request size is not a setting (rejected: fixed buffers, which were either slow or large). Evidence: reference/transfer-window.md.
- 2026-12-23-licence: MIT, chosen by the user, with `nulifyer` as the copyright holder; credits for other people's work stay with the user. Evidence: LICENSE.
- 2026-12-23-release: The code is at github.com/Nulifyer/DomainLogon. A pushed `v*` tag tests that commit, including the Samba lab, and publishes the three packages with the tag's version, as in the user's SqlLinqer; nuget.org trusts the workflow file by name, so there is no stored key. Evidence: .github/workflows/publish-nuget.yml.
- 2026-12-23-same-version: `DomainLogon.Sql` and `DomainLogon.Files` require exactly their own version of `DomainLogon`, chosen by the user, because they use its internal members. Evidence: src/Directory.Build.targets. Revisit when: the packages stop using each other's internals.

## Open decisions
- None.

## Superseded decisions
- 2026-12-22-name: `DomainPass` for the packages; replaced by 2026-12-23-name.
