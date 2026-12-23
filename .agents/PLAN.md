# Plan

## Goal
.NET apps on Linux, including minimal Alpine containers, can use Active Directory accounts for SQL Server and Windows file shares as easily as they can on Windows. Delivered as three NuGet packages: `DomainPass`, `DomainPass.Files` and `DomainPass.Sql`.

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
- [x] An app on the `-extra` Alpine runtime image, with no package installed in that stage, opens SQL Server as an AD account and runs queries through an ordinary `SqlConnection`.
- [x] The same app reads, writes, streams, lists, moves and deletes files on a signed share and on an encrypted share.
- [x] An MVC app and a single-file console job in the lab use the same types, configured from `appsettings.json`.
- [x] Both work with a password, a keytab and the process identity.
- [x] SQL and SMB keep working, with no caller action, for longer than one ticket lifetime.
- [x] One contract test suite passes against `System.IO` on a local folder and against `DomainFile` on a share, including exception types and `HResult`.
- [x] On a domain-joined Windows computer, local files are opened as the context's account.
- [x] The packages pass the same scenarios on Windows against a real Active Directory domain.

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
Phases 0 to 5 are done: feasibility, core and SQL, the SMB client, the `System.IO` API, DFS with recovery from restarts, and the check against and on Windows Server.

6. Release 1.0. Starts when the user asks for it.

## Open planning questions
- Whether to build the transfer window in reference/transfer-window.md before 1.0. It fixes the memory of parallel downloads and the speed of streams and uploads on slower networks.
