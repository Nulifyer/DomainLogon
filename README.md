# Nulifyer.Kerberos

Use an Active Directory account from .NET apps on Linux, including Alpine containers, without installing krb5 packages. The same code works on Windows.

| Package | Use it for |
| --- | --- |
| `Nulifyer.Kerberos` | Signing in |
| `Nulifyer.Kerberos.Sql` | SQL Server, through Microsoft.Data.SqlClient |
| `Nulifyer.Kerberos.Smb` | Windows file shares, with the methods of `System.IO` |

Two complete apps are in [samples](samples): an MVC web app with dependency injection, and a scheduled job in a single C# file.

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

## File shares

`SmbFileSystem` takes the context and has the methods you know from `File` and `Directory`:

```csharp
var shares = new SmbFileSystem(kerberos);

string text = await shares.File.ReadAllTextAsync(@"\\files1.corp.example\data\report.csv");
foreach (var path in shares.Directory.EnumerateFiles(@"\\corp.example\public\in", "*.csv"))
{
    await using Stream stream = shares.File.OpenRead(path);
}
```

`SmbFile`, `SmbDirectory`, `SmbFileInfo` and `SmbDirectoryInfo` are the static way. They use the context of the surrounding block:

```csharp
using (kerberos.Use())
{
    SmbFile.Copy(@"\\files1.corp.example\data\report.csv", "/tmp/report.csv");
}
```

- Local paths work too, so one piece of code can handle both.
- Build share paths with `SmbPath`. On Linux, `Path` does not understand `\\server\share`.
- DFS paths work, both `\\corp.example\public` and links to other servers.
- Use the server's real name. An alias or an IP address works only if the domain has a service principal name (SPN) for it.
- The server must support SMB 3.0 or later, which Windows Server has since 2012.
- Any .NET 10 image works, including the plain `runtime:10.0-alpine`.

Differences from `System.IO`:

- Symbolic links are listed, but a search through subfolders does not enter them.
- `FileStreamOptions.PreallocationSize` is ignored.
- `FileSystemWatcher`, access control lists and memory-mapped files are not available.

An open file whose connection is lost throws an `IOException`. Open it again to continue: the next call makes a new connection.

On Windows with the process identity, both packages use what Windows has built in.
