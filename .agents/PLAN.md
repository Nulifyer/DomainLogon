# Plan

## Goal
.NET apps on Linux, including minimal Alpine containers, can use Active Directory accounts for SQL Server and Windows file shares as easily as they can on Windows. Delivered as three NuGet packages: `Nulifyer.Kerberos`, `Nulifyer.Kerberos.Smb` and `Nulifyer.Kerberos.Sql`.

Request source: user request of 2026-12-22. Confirmed there:
- File access through "basically the same interface" as `System.IO`: read, write, stream and so on. A wrapping `using` for the Kerberos context is acceptable.
- Sign in with a service account that is passed in, or with the process identity.
- Works on Windows and on Linux, including containers.
- The runtime stage is an Alpine image with only the .NET 10 runtime. The build stage may use the SDK.
- All code is C#. No krb5 or similar Linux package.
- Tested with a compose container stack.
- It works with the user's SqlLinqer package.
- The main sign-in is a service account username and password (confirmed 2026-12-22). Keytabs are optional.
- Two kinds of app use it, both with `appsettings.json`: MVC web apps with dependency injection set up in `Program.cs`, and console apps such as scheduled jobs, without dependency injection and sometimes a single `Program.cs` file.

## Success conditions
- [ ] An app on the `-extra` Alpine runtime image, with no package installed in that stage, opens SQL Server as an AD account and runs queries through an ordinary `SqlConnection`.
- [ ] The same app reads, writes, streams, lists, moves and deletes files on a signed share and on an encrypted share.
- [ ] An MVC app and a single-file console job in the lab use the same types, configured from `appsettings.json`.
- [ ] Both work with a password, a keytab and the process identity.
- [ ] SQL and SMB keep working, with no caller action, for longer than one ticket lifetime.
- [ ] One contract test suite passes against `System.IO` on a local folder and against `SmbFile` on a share, including exception types and `HResult`.
- [ ] The packages pass the same scenarios on Windows against a real Active Directory domain.

## Scope
In: ticket acquisition, domain controller discovery, the SMB client with DFS paths, the SQL connection factory, the lab.
Out: NTLM, SMB1, Kerberos server side, a new TDS (SQL protocol) client, `FileSystemWatcher`, ACL editing, printers, named pipes, and acting as the signed-in web user (delegation).

## Product boundaries
- Linux has no ambient AD identity: a container's user ID is not a domain account, so something must be mounted or configured.
- `Microsoft.Data.SqlClient` refuses to open connections when .NET runs without ICU, and the plain Alpine image has none. Apps that use SQL therefore run on the `-extra` images. SMB has no such limit.
- No silent fallback to NTLM, RC4, guest or anonymous access.

## Architecture boundaries
[reference/design.md](reference/design.md) holds the agreed design.

## Phases
0. Feasibility: done. Evidence in [reference/findings.md](reference/findings.md).
1. Core and SQL: credentials, SRV discovery, ticket renewal, connection factory. Closes when the SQL lab tests pass on the agreed images from an MVC app and a single-file job, including a new connection after the first TGT expired.
2. SMB protocol client: connect, sign, encrypt, reauthenticate. Closes when the raw read and write tests pass on both shares, and an open handle survives ticket expiry.
3. `System.IO`-style API over it. Closes when the shared contract suite passes against both targets.
4. Resilience and reach: DFS, reconnect, parallel transfers, throughput baseline. Closes when a DFS path resolves in the lab and a restarted file server is recovered from.
5. Windows and real AD check, then 1.0. Closes when the lab scenarios pass on a Windows Server domain.

## Open planning questions
- None.
