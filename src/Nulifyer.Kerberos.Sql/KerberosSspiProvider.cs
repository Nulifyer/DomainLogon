using System.Buffers;
using Microsoft.Data.SqlClient;

namespace Nulifyer.Kerberos.Sql;

/// <summary>
/// Answers SqlClient's requests for sign-in tokens. SqlClient uses the instance as part of the pool's key and keeps
/// per-server state in it, so each factory has exactly one.
/// </summary>
internal sealed class KerberosSspiProvider(KerberosContext context) : SspiContextProvider
{
    private volatile string? registeredName;

    /// <summary>Gets the ticket that the next connection will need, as far as that is known.</summary>
    public Task PrepareAsync(CancellationToken cancellationToken) =>
        registeredName is { } name ? context.GetTicketAsync(name, cancellationToken) : context.SignInAsync(cancellationToken);

    protected override bool GenerateContext(ReadOnlySpan<byte> incomingBlob, IBufferWriter<byte> outgoingBlobWriter, SspiAuthenticationParameters authParams)
    {
        // The server's last message only confirms the sign-in.
        if (!incomingBlob.IsEmpty)
        {
            return true;
        }

        // For a default instance, SqlClient offers MSSQLSvc/host and then MSSQLSvc/host:1433. Either can be the registered one,
        // and returning false moves on to the second.
        var name = authParams.Resource;
        var isFirstOfTwo = !name.Contains(':');
        if (isFirstOfTwo && registeredName?.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase) == true)
        {
            return false;
        }

        try
        {
            outgoingBlobWriter.Write(context.GetTicket(name).Token.Span);
            registeredName = name;
            return true;
        }
        catch (KerberosException e) when (e.Failure == KerberosFailure.UnknownService && isFirstOfTwo)
        {
            return false;
        }
        catch (KerberosException e)
        {
            throw new SignInException(e);
        }
    }

    /// <summary>SqlClient copies the message and the stack trace into the text of its SqlException. Only the message helps there.</summary>
    private sealed class SignInException(KerberosException inner) : Exception(inner.Message, inner)
    {
        public override string? StackTrace => null;
    }
}
