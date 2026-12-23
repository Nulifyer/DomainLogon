namespace DomainLogon.Tests.Lab;

/// <summary>Accounts and hosts of the lab in <c>lab/compose.yaml</c>. Its passwords are throwaway test values.</summary>
internal static class LabEnvironment
{
    public const string Category = "Lab";
    public const string Domain = "corp.test";
    public const string Username = "appuser";
    public const string Password = "App!Passw0rd";
    public const string Keytab = "/keytabs/appuser.keytab";
    public const string TicketCache = "/keytabs/appuser.ccache";
    public const string SqlServer = "sql1.corp.test";
    public const string FileServer = "files1.corp.test";

    // Samba refuses to issue service tickets when the sign-in ends within two minutes.
    public static readonly TimeSpan ShortestLifetime = TimeSpan.FromSeconds(150);

    public static bool IsPresent => Environment.GetEnvironmentVariable("KERBEROS_LAB") == "1";

    /// <summary>True for the lab in <c>lab/windows</c>, which has a real Windows domain.</summary>
    public static bool IsWindowsServer => Environment.GetEnvironmentVariable("KERBEROS_LAB_SERVER") == "windows";

    public static KerberosContext SignIn(KerberosOptions? options = null) =>
        new(KerberosCredential.FromPassword(Domain, Username, Password), options);
}
