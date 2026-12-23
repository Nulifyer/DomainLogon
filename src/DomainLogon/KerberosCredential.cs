using System.Runtime.Versioning;
using Kerberos.NET.Credentials;
using Kerberos.NET.Crypto;
using Kerberos.NET.Entities;
using Microsoft.Win32.SafeHandles;

namespace DomainLogon;

/// <summary>The account to sign in with. Creating one does no network work and reads no files.</summary>
public abstract class KerberosCredential
{
    private protected KerberosCredential()
    {
    }

    /// <summary>
    /// The identity of the running process. On Windows, the account the process runs as. On Linux, the keytab named by
    /// <c>KRB5_CLIENT_KTNAME</c>, or else the ticket cache file named by <c>KRB5CCNAME</c>.
    /// </summary>
    public static KerberosCredential Process { get; } = new ProcessIdentity();

    /// <summary>A service account and its password.</summary>
    /// <param name="domain">The domain's DNS name, such as <c>corp.example</c>. Not the short name, such as <c>CORP</c>.</param>
    /// <param name="username">The account, as <c>svc-app</c>, <c>svc-app@corp.example</c> or <c>CORP\svc-app</c>.</param>
    /// <param name="password">The account's password.</param>
    public static KerberosCredential FromPassword(string domain, string username, string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        ArgumentException.ThrowIfNullOrEmpty(password);

        var realm = NormalizeDomain(domain, nameof(domain));
        return new Password(realm, NormalizeUsername(username, realm), password);
    }

    /// <summary>A keytab file, which holds an account's keys. It is read again at each sign-in, so it can be replaced while the app runs.</summary>
    /// <param name="path">The keytab file.</param>
    /// <param name="principal">The account, as <c>svc-app@CORP.EXAMPLE</c>. Needed only when the file holds several accounts.</param>
    public static KerberosCredential FromKeytab(string path, string? principal = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new Keytab(path, string.IsNullOrWhiteSpace(principal) ? null : principal.Trim());
    }

    /// <summary>A ticket cache file that another tool keeps up to date. It is only read, never written.</summary>
    /// <param name="path">The cache file. A <c>FILE:</c> prefix is accepted.</param>
    public static KerberosCredential FromTicketCache(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new TicketCache(path);
    }

    /// <summary>
    /// Chooses the account from configuration values: all three set means a service account, none set means <see cref="Process"/>.
    /// Anything in between is an error, so a missing password never falls back to another account.
    /// </summary>
    /// <param name="domain">The domain's DNS name, such as <c>corp.example</c>.</param>
    /// <param name="username">The account name.</param>
    /// <param name="password">The account's password.</param>
    public static KerberosCredential FromSettings(string? domain, string? username, string? password)
    {
        string[] missing =
        [
            .. string.IsNullOrWhiteSpace(domain) ? ["domain"] : Array.Empty<string>(),
            .. string.IsNullOrWhiteSpace(username) ? ["username"] : Array.Empty<string>(),
            .. string.IsNullOrEmpty(password) ? ["password"] : Array.Empty<string>()
        ];

        return missing.Length switch
        {
            0 => FromPassword(domain!, username!, password!),
            3 => Process,
            _ => throw new ArgumentException(
                $"The Kerberos settings are incomplete: {string.Join(" and ", missing)} missing. Set the domain, username and password, or none of them to use the process identity.")
        };
    }

    /// <summary>Reads what a sign-in needs. Called for every sign-in, because files can change.</summary>
    internal abstract SignInMaterial Load();

    /// <summary>Signs in to this Windows computer. The domain must have accepted the credential before.</summary>
    [SupportedOSPlatform("windows")]
    internal virtual SafeAccessTokenHandle SignInToWindows() => throw new KerberosException(
        KerberosFailure.NoLocalAccess,
        $"Windows needs the account's password to open local files as that account, and this is a {this}. Sign in with a password, or set {nameof(KerberosOptions)}.{nameof(KerberosOptions.LocalFilesAsProcess)}.");

    internal static string NormalizeDomain(string domain, string parameterName)
    {
        domain = domain.Trim().TrimEnd('.');
        if (!domain.Contains('.'))
        {
            throw new ArgumentException(
                $"'{domain}' is not a DNS name. Use the domain's full name, such as corp.example, because domain controllers are found through it.", parameterName);
        }

        return domain.ToUpperInvariant();
    }

    internal static string NormalizeUsername(string username, string realm)
    {
        username = username.Trim();

        // CORP\svc-app: the domain is already known, so only the account name matters.
        var backslash = username.IndexOf('\\');
        if (backslash >= 0)
        {
            username = username[(backslash + 1)..];
        }

        // A sign-in suffix that differs from the domain is part of the name, so it stays.
        var at = username.LastIndexOf('@');
        return at > 0 && username.AsSpan(at + 1).Equals(realm, StringComparison.OrdinalIgnoreCase) ? username[..at] : username;
    }

    private static string StripFilePrefix(string path) =>
        path.StartsWith("FILE:", StringComparison.OrdinalIgnoreCase) ? path["FILE:".Length..] : path;

    private static byte[] ReadFile(string path, string what)
    {
        try
        {
            return File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new KerberosException(KerberosFailure.Other, $"The {what} '{path}' could not be read: {e.Message}", e);
        }
    }

    private sealed class Password(string realm, string username, string password) : KerberosCredential
    {
        internal override SignInMaterial Load() =>
            // Kerberos.NET sends the name together with the domain. Only the enterprise type may contain an @: Windows refuses others, Samba does not.
            new(realm, $"{username}@{realm}", new KerberosPasswordCredential(username, password, realm) { PrincipalNameType = PrincipalNameType.NT_ENTERPRISE });

        [SupportedOSPlatform("windows")]
        internal override SafeAccessTokenHandle SignInToWindows() =>
            WindowsLogon.SignIn(username.Contains('@') ? username : $"{username}@{realm}", password);

        public override string ToString() => $"{username}@{realm}";
    }

    private sealed class Keytab(string path, string? principal) : KerberosCredential
    {
        internal override SignInMaterial Load()
        {
            var file = StripFilePrefix(path);
            var bytes = ReadFile(file, "keytab");
            KeyTable table;
            string[] principals;
            try
            {
                table = new KeyTable(bytes);
                principals = [.. table.Entries.Select(e => $"{string.Join('/', e.Principal.Name)}@{e.Principal.Realm}").Distinct(StringComparer.OrdinalIgnoreCase)];
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                throw new KerberosException(KerberosFailure.Other, $"'{file}' is not a valid keytab.", e);
            }

            var chosen = principal ?? principals switch
            {
                [var only] => only,
                [] => throw new KerberosException(KerberosFailure.Other, $"The keytab '{file}' is empty."),
                _ => throw new KerberosException(KerberosFailure.Other, $"The keytab '{file}' holds several accounts. Name the one to use: {string.Join(", ", principals)}.")
            };

            var at = chosen.LastIndexOf('@');
            if (at <= 0)
            {
                throw new KerberosException(KerberosFailure.Other, $"'{chosen}' must include its domain, as in svc-app@CORP.EXAMPLE.");
            }

            var realm = chosen[(at + 1)..].ToUpperInvariant();
            var name = chosen[..at];
            return new(realm, $"{name}@{realm}", new KeytabCredential(name, table, realm));
        }

        public override string ToString() => $"keytab {path}";
    }

    private sealed class TicketCache(string path) : KerberosCredential
    {
        internal override SignInMaterial Load()
        {
            var file = StripFilePrefix(path);
            if (file.IndexOf(':') > 1)
            {
                throw new KerberosException(KerberosFailure.NoProcessIdentity, $"The ticket cache '{path}' is not a file. Only FILE: caches are supported.");
            }

            return SignInMaterial.FromTicketCache(file, ReadFile(file, "ticket cache"));
        }

        public override string ToString() => $"ticket cache {path}";
    }

    private sealed class ProcessIdentity : KerberosCredential
    {
        internal override SignInMaterial Load()
        {
            if (Environment.GetEnvironmentVariable("KRB5_CLIENT_KTNAME") is { Length: > 0 } keytab)
            {
                return new Keytab(keytab, null).Load();
            }

            if (Environment.GetEnvironmentVariable("KRB5CCNAME") is { Length: > 0 } cache)
            {
                return new TicketCache(cache).Load();
            }

            throw new KerberosException(
                KerberosFailure.NoProcessIdentity,
                "This process has no domain identity. On Linux, set KRB5_CLIENT_KTNAME to a keytab file or KRB5CCNAME to a ticket cache file, or sign in with a username and password.");
        }

        public override string ToString() => "process identity";
    }
}
