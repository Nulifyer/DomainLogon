using Microsoft.Data.SqlClient;
using Nulifyer.Kerberos.Sql;

namespace Nulifyer.Kerberos.Tests.Lab;

[Trait("Category", LabEnvironment.Category)]
[Trait("Needs", "ICU")]
public sealed class SqlTests
{
    private const string WhoAmI = "SELECT SUSER_SNAME() + ' ' + CAST(CONNECTIONPROPERTY('auth_scheme') AS nvarchar(40))";

    // The lab's SQL Server has a self-signed certificate.
    private const string ConnectionString = "Server=" + LabEnvironment.SqlServer + ";TrustServerCertificate=true";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [LabFact]
    public async Task OpenAsync_signs_in_as_the_account()
    {
        using var context = LabEnvironment.SignIn();

        await using var connection = await new KerberosSqlConnectionFactory(ConnectionString, context).OpenAsync(Cancellation);

        Assert.Equal(@"CORP\appuser KERBEROS", await ReadAsync(connection));
    }

    [LabFact]
    public void Open_signs_in_as_the_account()
    {
        using var context = new KerberosContext(KerberosCredential.FromKeytab(LabEnvironment.Keytab));

        using var connection = new KerberosSqlConnectionFactory(ConnectionString, context).Open();

        using var command = new SqlCommand(WhoAmI, connection);
        Assert.Equal(@"CORP\appuser KERBEROS", command.ExecuteScalar());
    }

    [LabFact]
    public async Task A_library_can_open_the_connection_itself()
    {
        using var context = LabEnvironment.SignIn();
        await using var connection = new KerberosSqlConnectionFactory(ConnectionString, context).CreateConnection();

        await connection.OpenAsync(Cancellation);

        Assert.Equal(@"CORP\appuser KERBEROS", await ReadAsync(connection));
    }

    [LabFact]
    public async Task Concurrent_callers_share_the_pool()
    {
        using var context = LabEnvironment.SignIn();
        var factory = new KerberosSqlConnectionFactory(ConnectionString + ";Max Pool Size=5", context);

        var ids = await Task.WhenAll(Enumerable.Range(0, 40).Select(async _ =>
        {
            await using var connection = await factory.OpenAsync(Cancellation);
            Assert.Equal(@"CORP\appuser KERBEROS", await ReadAsync(connection));
            return connection.ClientConnectionId;
        }));

        Assert.InRange(ids.Distinct().Count(), 1, 5);
    }

    [LabFact]
    public async Task A_wrong_password_is_explained_on_every_path()
    {
        using var context = new KerberosContext(KerberosCredential.FromPassword(LabEnvironment.Domain, LabEnvironment.Username, "wrong"));
        var factory = new KerberosSqlConnectionFactory(ConnectionString, context);

        var direct = await Assert.ThrowsAsync<KerberosException>(() => factory.OpenAsync(Cancellation));
        await using var connection = factory.CreateConnection();
        var wrapped = await Assert.ThrowsAsync<SqlException>(() => connection.OpenAsync(Cancellation));

        Assert.Equal(KerberosFailure.WrongPassword, direct.Failure);
        Assert.Contains("rejected the password", wrapped.Message);
        Assert.DoesNotContain("   at ", wrapped.Message);
    }

    [LabFact]
    public async Task An_unregistered_server_name_is_explained()
    {
        using var context = LabEnvironment.SignIn();
        var factory = new KerberosSqlConnectionFactory(ConnectionString + ";Server SPN=MSSQLSvc/alias.corp.test:1433", context);

        var error = await Assert.ThrowsAsync<SqlException>(() => factory.OpenAsync(Cancellation));

        Assert.Contains("MSSQLSvc/alias.corp.test:1433", error.Message);
    }

    [LabFact]
    [Trait("Speed", "Slow")]
    public async Task New_connections_open_after_the_first_sign_in_expired()
    {
        using var context = LabEnvironment.SignIn(new() { TicketLifetime = LabEnvironment.ShortestLifetime });
        var factory = new KerberosSqlConnectionFactory(ConnectionString + ";Pooling=false", context);
        await using var early = await factory.OpenAsync(Cancellation);

        await Task.Delay(LabEnvironment.ShortestLifetime + TimeSpan.FromSeconds(5), Cancellation);
        await using var late = await factory.OpenAsync(Cancellation);
        await using var synchronous = factory.CreateConnection();
        synchronous.Open();

        Assert.Equal(@"CORP\appuser KERBEROS", await ReadAsync(early));
        Assert.Equal(@"CORP\appuser KERBEROS", await ReadAsync(late));
        Assert.Equal(@"CORP\appuser KERBEROS", await ReadAsync(synchronous));
    }

    private static async Task<object?> ReadAsync(SqlConnection connection)
    {
        await using var command = new SqlCommand(WhoAmI, connection);
        return await command.ExecuteScalarAsync(Cancellation);
    }
}
