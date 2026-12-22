# Nulifyer.Kerberos

Use an Active Directory account from .NET apps on Linux, including Alpine containers, without installing krb5 packages. The same code works on Windows.

| Package | Use it for |
| --- | --- |
| `Nulifyer.Kerberos` | Signing in |
| `Nulifyer.Kerberos.Sql` | SQL Server, through Microsoft.Data.SqlClient |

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
