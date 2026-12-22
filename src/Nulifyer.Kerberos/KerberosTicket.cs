namespace Nulifyer.Kerberos;

/// <summary>Proof of identity for one connection to one service. Use each instance once.</summary>
public sealed class KerberosTicket
{
    internal KerberosTicket(string service, ReadOnlyMemory<byte> token, ReadOnlyMemory<byte> sessionKey, DateTimeOffset expiresAt, DateTimeOffset renewAt)
    {
        Service = service;
        Token = token;
        SessionKey = sessionKey;
        ExpiresAt = expiresAt;
        RenewAt = renewAt;
    }

    /// <summary>The service name (SPN) the ticket is for, such as <c>cifs/files1.corp.example</c>.</summary>
    public string Service { get; }

    /// <summary>The SPNEGO token to send to the service.</summary>
    public ReadOnlyMemory<byte> Token { get; }

    /// <summary>The key shared with the service. Protocols such as SMB sign with keys derived from it.</summary>
    public ReadOnlyMemory<byte> SessionKey { get; }

    /// <summary>When the service stops accepting the ticket.</summary>
    public DateTimeOffset ExpiresAt { get; }

    /// <summary>When a long-lived session should replace the ticket. Always before <see cref="ExpiresAt"/>.</summary>
    public DateTimeOffset RenewAt { get; }
}
