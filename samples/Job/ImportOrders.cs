#:project ../../src/Nulifyer.Kerberos.Smb/Nulifyer.Kerberos.Smb.csproj
#:project ../../src/Nulifyer.Kerberos.Sql/Nulifyer.Kerberos.Sql.csproj
#:package SqlLinqer@4.0.0-rc.8
#:package Microsoft.Extensions.Configuration.Json@10.0.16
#:package Microsoft.Extensions.Configuration.EnvironmentVariables@10.0.16
#:package Microsoft.Extensions.Configuration.Binder@10.0.16
#:property PublishAot=false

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
