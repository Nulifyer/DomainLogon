using System.Data;
using Microsoft.Data.SqlClient;
using Nulifyer.Kerberos.Sql;

namespace Nulifyer.Kerberos.Tests.Sql;

[Trait("Needs", "ICU")]
public sealed class KerberosSqlConnectionFactoryTests : IDisposable
{
    private readonly KerberosContext context = new(KerberosCredential.FromPassword("corp.example", "svc-app", "secret"));

    public void Dispose() => context.Dispose();

    [Theory]
    [InlineData("Server=sql1.corp.example;User ID=sa;Password=x")]
    [InlineData("Server=sql1.corp.example;Authentication=ActiveDirectoryDefault")]
    public void A_connection_string_with_its_own_sign_in_is_rejected(string connectionString) =>
        Assert.Throws<ArgumentException>(() => new KerberosSqlConnectionFactory(connectionString, context));

    [Fact]
    public void CreateConnection_returns_an_unopened_connection_and_keeps_encryption_settings()
    {
        var factory = new KerberosSqlConnectionFactory("Server=sql1.corp.example;Database=App", context);

        using var connection = factory.CreateConnection();

        var actual = new SqlConnectionStringBuilder(connection.ConnectionString);
        Assert.Equal(ConnectionState.Closed, connection.State);
        Assert.True(actual.IntegratedSecurity);
        Assert.False(actual.TrustServerCertificate);
        Assert.Equal(SqlConnectionEncryptOption.Mandatory, actual.Encrypt);
    }

    [Fact]
    public void Connections_from_one_factory_share_a_pool()
    {
        var factory = new KerberosSqlConnectionFactory("Server=sql1.corp.example", context);

        using var first = factory.CreateConnection();
        using var second = factory.CreateConnection();

        Assert.NotSame(first, second);
        Assert.Same(first.SspiContextProvider, second.SspiContextProvider);
    }
}
