# Setup and usage examples

Written against the planned API with SqlLinqer 4.0.0-rc.8, and run in the lab on 2026-12-22 with stand-in classes. The `Nulifyer.*` packages do not exist yet. SQL ran as `db_datareader` and `db_datawriter` only.

Settings below use lab names. SQL Server's certificate must be one the container trusts. The lab's is self-signed, so it sets `database__trust_server_certificate=true`.

## Settings, both apps

`appsettings.json`:

```json
{
  "kerberos": {
    "domain": "corp.test",
    "username": "appuser"
  },
  "database": {
    "server": "sql1.corp.test",
    "name": "appdb"
  },
  "app_settings": {
    "export_folder": "\\\\files1.corp.test\\data\\exports",
    "import_folder": "\\\\files1.corp.test\\data\\in",
    "done_folder": "\\\\files1.corp.test\\data\\done"
  }
}
```

Set the password outside the file: `kerberos__password=...`

## MVC web app

Packages: `Nulifyer.Kerberos.Sql`, `Nulifyer.Kerberos.Smb`, `SqlLinqer`, `SqlLinqer.Extensions.DependencyInjection`. Runtime image: `aspnet:10.0-alpine-extra`.

`Program.cs`:

```csharp
using Microsoft.Data.SqlClient;
using Nulifyer.Kerberos;
using Nulifyer.Kerberos.Smb;
using Nulifyer.Kerberos.Sql;
using SqlLinqer;

var builder = WebApplication.CreateBuilder(args);

// Controllers
builder.Services.AddControllersWithViews();

// Kerberos. The password comes from the kerberos__password environment variable.
var kerberos = new KerberosContext(KerberosCredential.FromSettings(
    domain: builder.Configuration.GetValue<string>("kerberos:domain"),
    username: builder.Configuration.GetValue<string>("kerberos:username"),
    password: builder.Configuration.GetValue<string>("kerberos:password")));

// File shares
builder.Services.AddSingleton(new SmbFileSystem(kerberos));

// SQL Server
var settings = new SqlConnectionStringBuilder
{
    DataSource = builder.Configuration.GetValue<string>("database:server"),
    InitialCatalog = builder.Configuration.GetValue<string>("database:name"),
    IntegratedSecurity = true,
    TrustServerCertificate = builder.Configuration.GetValue("database:trust_server_certificate", false)
};
var sql = new KerberosSqlConnectionFactory(settings.ConnectionString, kerberos);
builder.Services.AddSqlLinqer(sql.CreateConnection, DbFlavor.SqlServer);

var app = builder.Build();
app.MapControllers();
app.Run();
```

`Models/Order.cs`:

```csharp
using SqlLinqer.Modeling;

[SqlTable("Orders")]
public class Order : SqlLinqerPrimaryKeyObject<Order, int>
{
    [SqlPrimaryKey(dbGenerated: true), SqlColumn("id")]
    public int Id { get; set; }

    [SqlColumn("customer")]
    public string Customer { get; set; } = "";

    [SqlColumn("total")]
    public decimal Total { get; set; }
}
```

`Controllers/OrdersController.cs`:

```csharp
using Microsoft.AspNetCore.Mvc;
using Nulifyer.Kerberos.Smb;
using SqlLinqer;
using SqlLinqer.Connections;

public class OrdersController(BaseConnector db, SmbFileSystem shares, IConfiguration config) : Controller
{
    [HttpGet("/orders")]
    public async Task<IActionResult> Index(string? customer, CancellationToken cancellationToken)
    {
        var query = Order.BeginSelect(db).SelectRootColumns();
        if (!string.IsNullOrWhiteSpace(customer))
            query.Where(order => order.Customer, customer, SqlOp.EQ);

        var response = await query
            .OrderBy(order => order.Id, SqlDir.ASC)
            .ExecuteAsync(cancellationToken: cancellationToken);
        return Json(response.GetResultOrThrow());
    }

    [HttpPost("/orders")]
    public async Task<IActionResult> Create(string customer, decimal total, CancellationToken cancellationToken)
    {
        var order = new Order { Customer = customer, Total = total };
        var response = await order.BeginInsertAuto(db).ExecuteAsync(cancellationToken: cancellationToken);
        response.GetResultOrThrow();
        order.Id = response.TouchedPrimaryKeys.Single();
        return Json(order);
    }

    [HttpPost("/orders/export")]
    public async Task<IActionResult> Export(CancellationToken cancellationToken)
    {
        var response = await Order.BeginSelect(db)
            .SelectRootColumns()
            .OrderBy(order => order.Id, SqlDir.ASC)
            .ExecuteAsync(cancellationToken: cancellationToken);
        var lines = response.GetResultOrThrow().Select(order => FormattableString.Invariant($"{order.Customer},{order.Total}"));

        var path = SmbPath.Combine(config.GetValue<string>("app_settings:export_folder")!, "orders.csv");
        await shares.File.WriteAllTextAsync(path, string.Join("\n", lines));
        return Ok();
    }
}
```

## Console job

Packages: `Nulifyer.Kerberos.Sql`, `Nulifyer.Kerberos.Smb`, `SqlLinqer`, and `Microsoft.Extensions.Configuration.Json`, `.EnvironmentVariables` and `.Binder`. Runtime image: `runtime:10.0-alpine-extra`.

`Program.cs`:

```csharp
using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Nulifyer.Kerberos;
using Nulifyer.Kerberos.Smb;
using Nulifyer.Kerberos.Sql;
using SqlLinqer;
using SqlLinqer.Connections;
using SqlLinqer.Modeling;

var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json")
    .AddEnvironmentVariables()
    .Build();

// Kerberos. The password comes from the kerberos__password environment variable.
using var kerberos = new KerberosContext(KerberosCredential.FromSettings(
    domain: config["kerberos:domain"],
    username: config["kerberos:username"],
    password: config["kerberos:password"]));

// SQL Server
var settings = new SqlConnectionStringBuilder
{
    DataSource = config["database:server"],
    InitialCatalog = config["database:name"],
    IntegratedSecurity = true,
    TrustServerCertificate = config.GetValue("database:trust_server_certificate", false)
};
var sql = new KerberosSqlConnectionFactory(settings.ConnectionString, kerberos);
var db = new ConnectionFactoryConnector(sql.CreateConnection, DbFlavor.SqlServer);

// Import every CSV on the share, then move it so the next run skips it.
var importFolder = config["app_settings:import_folder"]!;
var doneFolder = config["app_settings:done_folder"]!;

using (kerberos.Use())
{
    foreach (var path in SmbDirectory.EnumerateFiles(importFolder, "*.csv"))
    {
        var orders = (await SmbFile.ReadAllLinesAsync(path))
            .Select(line => line.Split(','))
            .Select(fields => new Order { Customer = fields[0], Total = decimal.Parse(fields[1], CultureInfo.InvariantCulture) })
            .ToList();

        // Commit only after the move, so a failed move does not import the file twice.
        await using var connection = await sql.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var response = await Order.BeginInsert(db).InsertAuto(orders).ExecuteAsync(transaction);
        response.GetResultOrThrow();
        SmbFile.Move(path, SmbPath.Combine(doneFolder, SmbPath.GetFileName(path)));
        await transaction.CommitAsync();

        Console.WriteLine($"Imported {orders.Count} orders from {SmbPath.GetFileName(path)}");
    }
}

[SqlTable("Orders")]
public class Order : SqlLinqerPrimaryKeyObject<Order, int>
{
    [SqlPrimaryKey(dbGenerated: true), SqlColumn("id")]
    public int Id { get; set; }

    [SqlColumn("customer")]
    public string Customer { get; set; } = "";

    [SqlColumn("total")]
    public decimal Total { get; set; }
}
```
