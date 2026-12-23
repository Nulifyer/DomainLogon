# Design

Agreed 2026-12-22.

## What callers write

`samples/` has a complete MVC app and a single-file console job, both with SqlLinqer. `lab/samples/check.sh` runs them.

Both app types use the same three classes: `KerberosContext`, `KerberosSqlConnectionFactory` and `DomainFileSystem`. All are thread-safe and meant to be created once.

- `FromSettings` with nothing set means the process identity, so a developer's Windows machine needs no secrets. A half-filled section is an error, never a fallback. `FromKeytab`, `FromPassword` and `Process` remain for explicit choices.
- `domain` is the AD DNS name, not the short NetBIOS name. It is separate from `username` because an account's sign-in suffix can differ from its domain.
- A keytab is optional: `FromKeytab(path)` reads the account name from the file when it holds one account.
- After the domain rejects the password, the context stops trying it and fails at once for a while. Retrying on every request could lock the account.
- `kerberos__password` as an environment variable overrides the file through normal .NET configuration, so no password belongs in `appsettings.json`.
- Creating a context does no network work, so a web app starts while the domain controller is down. A job can call `SignInAsync()` first to fail early.
- `CreateConnection()` returns an unopened `SqlConnection` for libraries that open it themselves, such as SqlLinqer, Dapper and EF Core. The ticket is then fetched during `Open`, synchronously when none is cached. `OpenAsync()` avoids that.
- Every file operation has sync and async forms, as in `System.IO`.
- Web apps inject `DomainFileSystem`; jobs can use the static `DomainFile` inside `Use()`. With no scope, `DomainFile` uses the process identity.
- There is no `AddKerberos` extension and no configuration package dependency: the setup lines in the samples are all there is.

## Lifetimes

The rule: keep the credential source, not the ticket.

| Object | Lifetime | Reason |
| --- | --- | --- |
| `KerberosContext` | The app, normally | SqlClient's pool opens connections whenever it needs them, and SMB must reauthenticate |
| Ticket-granting ticket | In memory, replaced before expiry | Avoids a sign-in for each connection |
| SQL service ticket | Needed only while connecting | An open SQL connection outlives it |
| SMB service ticket | Replaced before expiry on a live session | The server ends the session when it expires |
| `Use()` scope | The `using` block | Selects the identity for new calls. Streams already open keep working after it ends |

## Packages

**DomainLogon** owns credentials, domain controller discovery, tickets and renewal.
- Kerberos.NET stays internal: no public type exposes it, so it can be replaced.
- Discovery uses DNS SRV records through a small built-in resolver. An explicit KDC list overrides it.
- AES only by default. RC4 needs an explicit option.
- Errors say what to fix: unknown SPN, clock skew, wrong password, expired password, no domain controller found.

**DomainLogon.Sql** owns one SSPI provider for each context and server, so pooling works.
- `OpenAsync` fetches the ticket first, because SqlClient's callback is synchronous.
- It checks for ICU up front, and the error names the image to use.
- It never turns on `TrustServerCertificate`.

**DomainLogon.Files** owns the SMB 3 client and the file API.
- Dialects 3.0, 3.0.2 and 3.1.1. Signing always, encryption when the server or the share requires it.
- One TCP connection and session for each server and identity, shared by concurrent requests and closed when idle.
- On session expiry: reauthenticate the same session, then retry the refused request once.
- A dropped connection fails open streams with `IOException`. New calls reconnect, and opening an existing file is repeated once. There are no durable handles: an open stream does not survive a lost connection.
- DFS: a server that answers `PathNotCovered` is asked for the link's targets. A path that starts with the account's domain goes to a domain controller first. Answers are cached for as long as the server says, between 30 seconds and an hour, and the first target that answers is used from then on.
- A search that matches nothing returns an empty list, although the server answers with an error status.
- NTSTATUS codes map to the exceptions `System.IO` throws, with matching `HResult` values.
- `DomainPath` replaces `System.IO.Path` for share paths: on Linux, `Path.GetFileName` does not split on `\`.
- Types: `DomainFile`, `DomainDirectory`, `DomainPath`, `DomainFileInfo`, `DomainDirectoryInfo`, a seekable async `Stream`, and `DomainFileSystem`.

## Platform behavior

| Identity | Linux | Windows |
| --- | --- | --- |
| Password or keytab | Our client | Our client |
| Local files, password | The process | The account, by impersonation |
| Local files, keytab | The process | An error, unless `LocalFilesAsProcess` is set |
| Process | Keytab or ticket cache named by the standard variables | `System.IO` and SqlClient built-in sign-in |

Local files on Windows: `KerberosContext.RunLocallyAsync` signs in to the domain, then gets a token with `LogonUser` (network logon) and keeps it until the context is disposed. Only the opening, listing, moving or deleting runs impersonated. Windows checks access then, so an open stream keeps working. The domain sees a wrong password once, not twice. No fallback to the process account: a failed logon is an error.

On Windows the process path therefore keeps the operating system's own DFS, caching and group managed service accounts, and needs no native interop from us.
