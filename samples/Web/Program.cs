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
