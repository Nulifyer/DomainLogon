using Kerberos.NET;
using Kerberos.NET.Client;
using Kerberos.NET.Credentials;
using Kerberos.NET.Entities;

namespace Nulifyer.Kerberos;

/// <summary>What one sign-in uses: either a credential to send to the domain controller, or a sign-in that another tool already made.</summary>
internal sealed record SignInMaterial(string Realm, string Account, global::Kerberos.NET.Credentials.KerberosCredential? Credential, TicketCacheEntry? CachedSignIn = null)
{
    // A name with an @ is a sign-in name (UPN) whose suffix is not the domain. Only the enterprise type lets the domain look it up.
    internal static PrincipalNameType NameType(string username) =>
        username.Contains('@') ? PrincipalNameType.NT_ENTERPRISE : PrincipalNameType.NT_PRINCIPAL;

    internal static SignInMaterial FromTicketCache(string path, byte[] bytes)
    {
        Krb5TicketCache cache;
        try
        {
            cache = new Krb5TicketCache(bytes);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            throw new KerberosException(KerberosFailure.Other, $"'{path}' is not a valid ticket cache.", e);
        }

        var owner = cache.Krb5Cache.DefaultPrincipalName;
        if (owner?.Realm is not { Length: > 0 } realm)
        {
            throw new KerberosException(KerberosFailure.TicketExpired, $"The ticket cache '{path}' is empty.");
        }

        // The file's cache type cannot hold new tickets without writing them to the file, so only the sign-in is taken from it.
        var name = $"krbtgt/{realm}";
        var signIn = cache.GetCacheItem<KerberosClientCacheEntry>(name);
        return signIn.KdcResponse is null
            ? throw new KerberosException(KerberosFailure.TicketExpired, $"The ticket cache '{path}' holds no sign-in to {realm}.")
            : new(realm, $"{string.Join('/', owner.Name)}@{realm}", null, new TicketCacheEntry { Key = name, Expires = signIn.EndTime, RenewUntil = signIn.RenewTill, Value = signIn });
    }
}
