using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace DomainLogon;

/// <summary>Signs a domain account in to this Windows computer, so that Windows checks access to local files for that account.</summary>
[SupportedOSPlatform("windows")]
internal static partial class WindowsLogon
{
    // The kind of sign-in a file server makes. It is the fastest, and by default every domain account may make it.
    private const int NetworkLogon = 3;
    private const int DefaultProvider = 0;
    private const int LogonTypeNotGranted = 1385;

    /// <param name="username">The account as <c>svc-app@CORP.EXAMPLE</c>.</param>
    /// <param name="password">A password that the domain has just accepted, so that a refusal is about this computer.</param>
    /// <exception cref="KerberosException">This computer refused the sign-in.</exception>
    public static SafeAccessTokenHandle SignIn(string username, string password)
    {
        if (LogonUser(username, null, password, NetworkLogon, DefaultProvider, out var token))
        {
            return token;
        }

        var code = Marshal.GetLastPInvokeError();
        token.Dispose();
        var advice = code == LogonTypeNotGranted
            ? "Give the account the right \"Access this computer from the network\"."
            : "The computer must be joined to the account's domain, or to one that trusts it.";
        throw new KerberosException(
            KerberosFailure.NoLocalAccess,
            $"Windows did not sign '{username}' in to this computer: {Marshal.GetPInvokeErrorMessage(code).TrimEnd()} ({code}). {advice} To open local files as the process instead, set {nameof(KerberosOptions)}.{nameof(KerberosOptions.LocalFilesAsProcess)}.");
    }

    [LibraryImport("advapi32.dll", EntryPoint = "LogonUserW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool LogonUser(string username, string? domain, string password, int type, int provider, out SafeAccessTokenHandle token);
}
