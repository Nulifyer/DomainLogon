namespace DomainLogon;

/// <summary>Why a Kerberos sign-in or ticket request failed.</summary>
public enum KerberosFailure
{
    /// <summary>The domain controller answered with an error that has no more specific value here.</summary>
    Other,

    /// <summary>No domain controller could be found or reached.</summary>
    NoDomainController,

    /// <summary>The domain does not know the account.</summary>
    UnknownAccount,

    /// <summary>The password or keytab is wrong.</summary>
    WrongPassword,

    /// <summary>The password has expired and must be changed.</summary>
    PasswordExpired,

    /// <summary>The account is disabled, locked or expired.</summary>
    AccountDisabled,

    /// <summary>The clocks of this machine and the domain controller differ too much.</summary>
    ClockSkew,

    /// <summary>The domain has no account with the requested service name (SPN).</summary>
    UnknownService,

    /// <summary>The account and the domain have no encryption type in common.</summary>
    NoSharedEncryption,

    /// <summary>The ticket cache holds no usable ticket.</summary>
    TicketExpired,

    /// <summary>No process identity is configured on this machine.</summary>
    NoProcessIdentity,

    /// <summary>Windows did not let the account use local files on this computer.</summary>
    NoLocalAccess
}

/// <summary>A Kerberos sign-in or ticket request failed.</summary>
public sealed class KerberosException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="failure">Why the request failed.</param>
    /// <param name="message">What failed and what to check.</param>
    /// <param name="innerException">The underlying error, if any.</param>
    public KerberosException(KerberosFailure failure, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Failure = failure;
    }

    /// <summary>Why the request failed.</summary>
    public KerberosFailure Failure { get; }
}
