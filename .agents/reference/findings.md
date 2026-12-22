# Feasibility findings

Observed 2026-12-22 with `lab/`: Samba 4.22 AD, SQL Server 2022 CU28 and 2025 CU11, Kerberos.NET 4.6.168, SMBLibrary 1.5.8.1, SqlClient 8.0.0, .NET 10.0.16.

## Client

"Probe" is the feasibility program at commit 53879c9, `lab/probe`. The lab tests have replaced it.

| Finding | Basis |
| --- | --- |
| The original problem reproduces: SqlClient's built-in sign-in needs `libgssapi_krb5.so.2`, which Alpine images lack. | Probe |
| Tickets from a password and from a keytab work in pure C#. | Probe |
| `SqlConnection.SspiContextProvider` (public since SqlClient 7.0) accepts our token. SQL Server reports `CORP\appuser via KERBEROS`. | Probe |
| Signed and encrypted SMB 3.1.1 work on plain `runtime:10.0-alpine`. | Probe |
| SqlClient throws "Globalization Invariant Mode is not supported" on plain `10.0-alpine`. App settings cannot override it, because SqlClient also reads the image's environment variable. | Probe, and `LocalAppContextSwitches.cs` |
| SQL works on `10.0-alpine-extra` as shipped. It also works on plain `10.0-alpine` with the ICU files copied from the SDK image and `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false`. Image sizes were 149 MB and 153 MB, against 110 MB for plain. | Probe |
| Microsoft's app-local ICU package has no musl (Alpine) build. | NuGet |
| An open SQL connection keeps working after its ticket expires. | Probe, `expiry` |
| An open SMB session fails after its ticket expires, with `STATUS_NETWORK_SESSION_EXPIRED` (0xC000035C). MS-SMB2 expects the client to reauthenticate and retry. | Probe, `expiry` |
| Kerberos.NET does not sign in again once its TGT has expired, so the core package must. | Probe, `expiry` |
| 40 concurrent opens through one provider used 10 pooled connections. | Probe |
| SqlClient's pool key includes the provider by reference. A new provider for each connection would give each its own pool. | `ConnectionPoolKey.cs` |
| SqlClient writes per-connection state into the shared provider, so a provider must not serve different servers. | `SspiContextProvider.cs`; race not reproduced |
| The provider call is synchronous and receives no TLS channel binding, so a server that requires Extended Protection refuses it. | Source, and see [Windows](#windows) |
| Kerberos.NET ships no SRV lookup for Linux. A small C# resolver was enough. | Source and probe |
| SMBLibrary's file API is synchronous, and its client has no session-expiry handling. | Source |
| SqlClient 8.0.0 pulls `Microsoft.Bcl.Cryptography` 10.0.15, flagged by GHSA-jhxf-6qff-p2jg. 10.0.16 is published. | Restore warning |

## App shapes

| Finding | Basis |
| --- | --- |
| An MVC app on `aspnet:10.0-alpine-extra`, with one singleton factory injected into a controller, signed in on 33 of 33 requests, 30 of them concurrent. | Throwaway app |
| A single-file `app.cs` job on `runtime:10.0-alpine-extra`, configured by `appsettings.json`, signed in. | Throwaway app |
| `dotnet publish app.cs` does not copy `appsettings.json`; the Dockerfile must. | Throwaway app |
| `dotnet publish app.cs` defaults to native AOT, which fails on the SDK Alpine image for lack of a linker. `#:property PublishAot=false` fixes it. Whether the libraries work under AOT is untested. | Throwaway app |
| SqlLinqer 4.0.0-rc.8 works unchanged: `AddSqlLinqer(sql.CreateConnection, ...)` and `ConnectionFactoryConnector`. Reads, inserts, generated keys and a caller's transaction were run. Streaming, TVP inserts and stored procedures were not. | Throwaway apps |
| Password sign-in works for SMB reads, writes, listing and moves. | Throwaway apps |
| On Linux, `Path.GetFileName` returns a whole `\\server\share\file` path unchanged. | Throwaway app |
| Samba answers a search with no matches with `STATUS_NO_SUCH_FILE`. | Throwaway app |
| Kerberos sign-in with the NetBIOS domain name (`CORP`) fails: no domain controller is found for it. | `smbclient` |
| The user's apps use snake_case setting names, direct `GetValue` reads and concrete singletons. | `DocReader/Program.cs` |

## Lab

| Finding | Where it is handled |
| --- | --- |
| Samba provisioning crashes in a rootless container, because it maps groups to IDs from 3000000 up. | `lab/dc/Dockerfile` |
| Samba cannot write `security.*` attributes in a rootless container. | `lab/dc/entry.sh` |
| SQL Server resolves the bare domain name `CORP` as a host, and needs PTR records that return full names. | `lab/dc/entry.sh` |
| Podman's own DNS answers reverse lookups with container names. | `resolv.conf` mounts in `lab/compose.yaml` |

## Windows

Observed 2026-12-22 with `lab/windows/`: Windows Server 2025 as domain controller and file server, SQL Server 2025 Express.

| Finding | Where it is handled |
| --- | --- |
| Windows answers `KDC_ERR_C_PRINCIPAL_UNKNOWN` for the name `appuser@CORP.TEST` with type `NT_PRINCIPAL`. Samba accepts it. | `KerberosCredential.FromPassword` |
| The domain controller closes an idle Kerberos connection after 40.5 s. Kerberos.NET's pool reused it, waited 10 s and threw `TaskCanceledException`. | `KdcTransport` |
| SQL Server Extended Protection "Required": passed-in accounts are refused from Linux and from Windows ("Channel Bindings from this client are missing"), with or without forced encryption. SqlClient's own sign-in with the Windows process identity passes. "Allowed": both pass. | README |
| Without a joined computer, the logon for local files fails with error 1326. | `WindowsLogon` |
| A second name added with `netdom computername /add` gets its service principal names, so shares open under it. | `lab/windows/services.ps1` |
| Making a DFS root of the domain fails with "invalid parameter" until the server restarts after getting a second name. | `lab/windows/dfs.ps1` |
| Alpine takes "no such name" for the IPv6 lookup as final, even when IPv4 has an address. | `lab/windows/tunnel/dnsmasq.conf` |

## Older .NET versions

Checked 2026-12-22 by compiling the code for each target.

- `net8.0` (which also serves .NET 9) needs little: an alias for `System.Threading.Lock`, `Aes.Key` in place of `Aes.SetKey`, and SqlClient 7.1.2. The `-extra` Alpine images exist for 8.0 and 9.0. Nothing was run on them.
- SqlClient 8.0.0 supports only .NET 10 and .NET Framework. Its `netstandard2.0` assembly is a stub, 92 KB against 1.7 MB.
- `netstandard2.0` and `netstandard2.1` lack many of the APIs used. Neither they nor `Microsoft.Bcl.Cryptography` offers AES-GCM and AES-CCM for .NET Framework, which encrypted shares need.

## SMB signing

Samba 4.22.11 in the lab signs with AES-CMAC only. It refuses AES-GMAC because that reuses nonces when a session gets a second connection. The client therefore uses AES-CMAC everywhere. Every SMB 3 server supports it.

## DFS in Samba

- A listing marks a DFS link with reparse tag 0x8000000A in the field for the extended attribute size.
- Opening a link itself as a directory with the "open reparse point" option gives `STATUS_NOT_A_DIRECTORY`, not `STATUS_PATH_NOT_COVERED`.
- The domain controller answers `\\corp.test\sysvol` for both the DNS name and the short name. Domain-based namespaces on file servers exist only in Windows domains, and work: see `lab/windows/dfs.ps1`.

## Throughput and memory

Measured 2026-12-22 with `lab/bench`, commit d016cb0, on one 16-thread Ryzen 7 3700X. Median of 3 runs in MB/s unless noted. Shares were in memory, and the client ran in `runtime:10.0-alpine`. Network delay came from a relay, 1 run each.

| Work | Signed | Encrypted | Signed, 1 ms round trip | Signed, 10 ms |
| --- | --- | --- | --- | --- |
| `File.Copy` to the share | 373 | 768 | 145 | 24 |
| `File.Copy` from the share | 675 | 1737 | 553 | 228 |
| Stream, 80 KB writes | 368 | 857 | 145 | 23 |
| Stream, 80 KB reads | 423 | 1014 | 155 | 24 |
| Stream, 16 MiB writes | 776 | 1870 | 714 | 412 |
| Stream, 16 MiB reads | 764 | 2046 | 707 | 394 |
| `smbclient` upload, download | 392, 579 | 1106, 1287 | | |
| 4 KB files written one by one, 32 at once, per second | 2233, 1836 | 2339, 1799 | | |
| 4 KB files read one by one, 32 at once, per second | 2582, 7435 | 2971, 7701 | 218, 5272 | 25, 778 |

- Signed transfers stop near 800 MB/s because one Samba process signs for the whole connection.
- A stream sends or reads 256 KiB at a time and waits for each answer, unless the caller's buffer is larger. Uploads by `File.Copy` go through the same path. Only calls with more than 1 MiB run several requests at once. That is why delay hurts them so much.
- Creating many small files is limited by the Samba process, not by the client.

Memory, as resident set size:

| Case | MiB |
| --- | --- |
| Empty .NET app | 26 |
| After sign-in and the first share access | 51 |
| Added by one copy or stream, any file size | 5 to 30 |
| Added by 64 uploads with `File.Copy` at once | 52 |
| Added by 64 downloads at once, reading 64 KiB at a time | 46 |
| Added by 16, 64, 128 downloads at once with `CopyToAsync` | 150, 574, 1126 |

- `CopyToAsync` and `File.Copy` from a share hold about 9 MiB each: two 4 MiB buffers, plus requests. In a container with 128 MB, 8 at once worked and 16 ended with "Out of memory".
- A 1 MiB transfer with its header does not fit a 1 MiB pooled buffer, so it takes one of 2 MiB.
- Smaller fixed buffers were tried: 2 x 1 MiB needed 150 MiB for 64 downloads, but copied at 81 to 85 MB/s with a 10 ms round trip instead of 228.

Inside the Windows Server guest, signed, 256 MB files: 80 KB writes 462, 80 KB reads 539, 16 MiB writes 859, 16 MiB reads 902. Windows' own client reached 1860 to 3495 there, but client and server were the same machine and it caches in the kernel, so this does not predict a network. Files of 1 GB measured only the guest's slow disk.
