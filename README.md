# DomainLogon

Use an Active Directory account from .NET apps on Linux, including Alpine containers, without installing krb5 packages. The same code works on Windows.

| Package | Use it for |
| --- | --- |
| `DomainLogon` | Signing in |
| `DomainLogon.Sql` | SQL Server, through Microsoft.Data.SqlClient |
| `DomainLogon.Files` | Windows file shares and local files, with the methods of `System.IO` |

Use the same version of each. NuGet warns you when they differ.

Two complete apps are in [samples](https://github.com/Nulifyer/DomainLogon/tree/main/samples): an MVC web app with dependency injection, and a scheduled job in a single C# file.

## Sign in

```csharp
var kerberos = new KerberosContext(KerberosCredential.FromPassword("corp.example", "svc-app", password));
```

Create one context and share it. It signs in when first needed and replaces its tickets before they expire.
The domain is its DNS name, not the short name. Domain controllers are found through DNS.

`KerberosCredential.FromSettings(domain, username, password)` does the same from configuration values. With none of the three set, it uses the identity of the process: on Windows the account the app runs as, and on Linux the keytab named by `KRB5_CLIENT_KTNAME` or the ticket cache file named by `KRB5CCNAME`.

## SQL Server

```csharp
var sql = new KerberosSqlConnectionFactory("Server=sql1.corp.example;Database=App", kerberos);

await using var connection = await sql.OpenAsync();
```

`sql.CreateConnection()` returns an unopened connection for libraries that open it themselves, such as Dapper, EF Core and SqlLinqer.

SqlClient needs ICU, so use an Alpine image that ends in `-extra`: `mcr.microsoft.com/dotnet/runtime:10.0-alpine-extra` or `mcr.microsoft.com/dotnet/aspnet:10.0-alpine-extra`.

A SQL Server whose "Extended Protection" is set to "Required" refuses an account that you pass in, with "The login is from an untrusted domain". SqlClient does not give this package what it needs to pass that check. "Allowed" and "Off", the default, work. On Windows, the process identity works with all three.

## File shares

`DomainFileSystem` takes the context and has the methods you know from `File` and `Directory`:

```csharp
var shares = new DomainFileSystem(kerberos);

string text = await shares.File.ReadAllTextAsync(@"\\files1.corp.example\data\report.csv");
foreach (var path in shares.Directory.EnumerateFiles(@"\\corp.example\public\in", "*.csv"))
{
    await using Stream stream = shares.File.OpenRead(path);
}
```

`DomainFile`, `DomainDirectory`, `DomainFileInfo` and `DomainDirectoryInfo` are the static way. They use the context of the surrounding block:

```csharp
using (kerberos.Use())
{
    DomainFile.Copy(@"\\files1.corp.example\data\report.csv", "/tmp/report.csv");
}
```

- Local paths work too, so one piece of code can handle both. See [Local files](#local-files) for the account they use.
- Build share paths with `DomainPath`. On Linux, `Path` does not understand `\\server\share`.
- DFS paths work, both `\\corp.example\public` and links to other servers.
- Use the server's real name. An alias or an IP address works only if the domain has a service principal name (SPN) for it.
- The server must support SMB 3.0 or later, which Windows Server has since 2012.
- Any .NET 10 image works, including the plain `runtime:10.0-alpine`.

### Local files

On Windows, `DomainFileSystem` and `DomainFile` open local paths as your account too. Plain `File` always uses the account that runs the process, even inside a `Use()` block:

```csharp
using (kerberos.Use())
{
    DomainFile.WriteAllText(@"D:\import\in.csv", text); // as svc-app
    File.Delete(@"C:\Temp\old.log");                    // as the process
}
```

- The computer must be joined to the account's domain, or to one that trusts it.
- The account must sign in with a password. A keytab is not enough for Windows.
- The account needs its own access to every local folder you use, including `%TEMP%`. Mapped drives such as `Z:` do not work; use the share path.

If one of these does not hold, set `new KerberosOptions { LocalFilesAsProcess = true }` to open local files as the process.

On Linux, a domain account does not exist for the local disk. Local files are always opened as the user that runs the process.

### Speed and memory

Streams on a share read ahead and write behind. Their buffers start at 512 KB, grow when the network needs it, and shrink when your code is the slow part. You only set the limits, and only if the defaults do not fit:

```csharp
var kerberos = new KerberosContext(credential, new KerberosOptions
{
    MaxFileBufferSize = 32 * 1024 * 1024,       // one open file; the default is 16 MB
    MaxTotalFileBufferSize = 64 * 1024 * 1024   // all open files together; the default is 1/8 of the memory .NET may use
});
```

- Raise `MaxFileBufferSize` for a fast connection to a distant server. It needs about twice the speed times the round trip: 500 MB/s with 10 ms is 10 MB.
- Lower `MaxTotalFileBufferSize` when memory is short. Every open file still gets 256 KB.
- A file that others may write to (`FileShare.Write`) is not read ahead, so that you see their changes.

### Differences from `System.IO`

- Symbolic links are listed, but a search through subfolders does not enter them.
- `FileStreamOptions.PreallocationSize` is ignored.
- `FileStreamOptions.BufferSize` sets the size only with `FileOptions.RandomAccess`. 0 or 1 turns buffering off, as usual.
- A write that fails can throw at a later write, at `Flush` or when the stream closes, and every call after it throws too. The file can then have a gap. Call `Flush` where you must know that the server has everything.
- `FileSystemWatcher`, access control lists and memory-mapped files are not available.

An open file whose connection is lost throws an `IOException`. Open it again to continue: the next call makes a new connection.

On Windows with the process identity, both packages use what Windows has built in.
