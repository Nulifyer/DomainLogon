using System.Globalization;
using Microsoft.Data.SqlClient;

namespace Nulifyer.Kerberos.Sql;

/// <summary>
/// Makes connections to one SQL Server database, signed in with a <see cref="KerberosContext"/>.
/// Create it once and share it, because each factory has its own connection pool.
/// </summary>
public sealed class KerberosSqlConnectionFactory
{
    private readonly KerberosContext context;
    private readonly string connectionString;
    private readonly KerberosSspiProvider? provider;

    /// <summary>Creates a factory. It does no network work.</summary>
    /// <param name="connectionString">
    /// A connection string without a user or password. Use the server's own DNS name, not an IP address, because the ticket is issued for that name.
    /// </param>
    /// <param name="context">The account to connect with.</param>
    /// <exception cref="ArgumentException">The connection string holds a SQL sign-in or names another authentication method.</exception>
    /// <exception cref="PlatformNotSupportedException">The machine has no ICU libraries, which SqlClient needs.</exception>
    public KerberosSqlConnectionFactory(string connectionString, KerberosContext context)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(context);
        ThrowIfNoCultures();

        var builder = new SqlConnectionStringBuilder(connectionString);
        if (builder.UserID.Length > 0 || builder.Password.Length > 0)
        {
            throw new ArgumentException("The connection string has a SQL user or password. Remove them: the Kerberos context supplies the account.", nameof(connectionString));
        }

        if (builder.Authentication != SqlAuthenticationMethod.NotSpecified)
        {
            throw new ArgumentException($"The connection string asks for '{builder.Authentication}' authentication. Remove it: the Kerberos context supplies the account.", nameof(connectionString));
        }

        builder.IntegratedSecurity = true;
        this.connectionString = builder.ConnectionString;
        this.context = context;
        // For the process identity on Windows, SqlClient's own integrated security already works.
        provider = context.IsWindowsIdentity ? null : new KerberosSspiProvider(context);
    }

    /// <summary>Returns a new, unopened connection, for libraries that open connections themselves. The caller disposes it.</summary>
    public SqlConnection CreateConnection() => new(connectionString) { SspiContextProvider = provider };

    /// <summary>Opens a connection. The caller disposes it.</summary>
    /// <exception cref="SqlException">The connection failed. For a sign-in problem, the message says what to fix.</exception>
    public SqlConnection Open()
    {
        var connection = CreateConnection();
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Opens a connection without blocking a thread while it gets tickets. The caller disposes it.</summary>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    /// <exception cref="SqlException">The connection failed.</exception>
    /// <exception cref="KerberosException">The domain refused the sign-in or could not be reached.</exception>
    public async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken = default)
    {
        KerberosException? signInFailure = null;
        if (provider is not null)
        {
            try
            {
                // SqlClient asks for the ticket in a synchronous callback. Getting it first means the callback does not wait.
                await provider.PrepareAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (KerberosException e)
            {
                // The pool can still hold an open connection, which needs no ticket.
                signInFailure = e;
            }
        }

        var connection = CreateConnection();
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch (Exception e)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            if (e is SqlException && signInFailure is not null)
            {
                throw signInFailure;
            }

            throw;
        }
    }

    /// <summary>
    /// SqlClient fails deep inside Open, with a message about globalization, when .NET runs without ICU, as in Microsoft's plain Alpine images.
    /// </summary>
    private static void ThrowIfNoCultures()
    {
        bool isInvariant;
        try
        {
            isInvariant = CultureInfo.GetCultureInfo("en-US").EnglishName.Contains("Invariant", StringComparison.Ordinal);
        }
        catch (CultureNotFoundException)
        {
            isInvariant = true;
        }

        if (isInvariant)
        {
            throw new PlatformNotSupportedException(
                "Microsoft.Data.SqlClient does not work in globalization-invariant mode. In a container, use an image that ends in '-extra', "
                + "such as mcr.microsoft.com/dotnet/runtime:10.0-alpine-extra or mcr.microsoft.com/dotnet/aspnet:10.0-alpine-extra. "
                + "Elsewhere, install the ICU libraries and set DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false.");
        }
    }
}
