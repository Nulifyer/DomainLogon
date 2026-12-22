using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Sockets;
using System.Security.Principal;
using Kerberos.NET;
using Kerberos.NET.Client;
using Kerberos.NET.Configuration;
using Kerberos.NET.Crypto;
using Kerberos.NET.Dns;
using Kerberos.NET.Entities;
using Kerberos.NET.Transport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32.SafeHandles;

namespace DomainPass;

/// <summary>
/// One signed-in account. Create it once and share it: it is safe to use from many threads, signs in when first needed,
/// and replaces its tickets before they expire.
/// </summary>
public sealed class KerberosContext : IDisposable
{
    // Repeating a rejected password can lock the account, so the rejection stands for this long.
    private static readonly TimeSpan RejectedPasswordPause = TimeSpan.FromMinutes(15);
    // How long to wait before trying again to replace a ticket that could not be replaced.
    private static readonly TimeSpan RenewalRetry = TimeSpan.FromSeconds(30);
    private static readonly AsyncLocal<KerberosContext?> Ambient = new();
    private static readonly Lazy<KerberosContext> ProcessContext = new(() => new(KerberosCredential.Process));

    private readonly KerberosCredential credential;
    private readonly KerberosOptions options;
    private readonly ILogger logger;
    private readonly Lock sync = new();
    private Task<SignedInSession>? session;
    private (KerberosException Error, DateTimeOffset Until)? rejection;
    private readonly Lock windowsSync = new();
    private SafeAccessTokenHandle? windowsToken;
    private bool disposed;

    static KerberosContext()
    {
        // Kerberos.NET can query SRV records only on Windows. Elsewhere it has no resolver at all, so this replaces nothing.
        if (!OperatingSystem.IsWindows())
        {
            DnsQuery.RegisterImplementation(SrvResolver.Default);
        }

        // Kerberos.NET fails, rather than waits, above this many connections to one controller. Its default is 10.
        TcpKerberosTransport.MaxPoolSize = Math.Max(TcpKerberosTransport.MaxPoolSize, 100);
    }

    /// <summary>Creates a context. It does no network work until a ticket is needed, or <see cref="SignInAsync"/> is called.</summary>
    /// <param name="credential">The account to sign in with.</param>
    /// <param name="options">Optional settings.</param>
    public KerberosContext(KerberosCredential credential, KerberosOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(credential);
        this.credential = credential;
        this.options = options ?? new();
        logger = (ILogger?)this.options.LoggerFactory?.CreateLogger<KerberosContext>() ?? NullLogger.Instance;
    }

    /// <summary>The context chosen by the innermost <see cref="Use"/> block, or the process identity when there is none.</summary>
    public static KerberosContext Current => Ambient.Value ?? ProcessContext.Value;

    /// <summary>
    /// True when Windows itself signs in, which is the case for <see cref="KerberosCredential.Process"/> on Windows.
    /// This context then issues no tickets; use the platform's own integrated security.
    /// </summary>
    public bool IsWindowsIdentity => ReferenceEquals(credential, KerberosCredential.Process) && OperatingSystem.IsWindows();

    /// <summary>Raised once, when the context is disposed, so that connections made with it can close.</summary>
    internal event Action? Disposing;

    /// <summary>Makes this the current context until the result is disposed. It follows <c>await</c>, and other requests are not affected.</summary>
    public IDisposable Use()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var scope = new Scope(Ambient.Value);
        Ambient.Value = this;
        return scope;
    }

    /// <summary>Signs in now, so that a wrong password or an unreachable domain shows up early. Optional.</summary>
    /// <param name="cancellationToken">Stops waiting for the sign-in.</param>
    /// <exception cref="KerberosException">The sign-in failed.</exception>
    public async Task SignInAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!IsWindowsIdentity)
        {
            await GetSessionAsync(replace: null, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Gets proof of identity for one connection to a service, signing in first when needed.</summary>
    /// <param name="service">The service name (SPN), such as <c>cifs/files1.corp.example</c>.</param>
    /// <param name="cancellationToken">Stops waiting for the ticket.</param>
    /// <exception cref="KerberosException">The sign-in or the request failed.</exception>
    public async Task<KerberosTicket> GetTicketAsync(string service, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        ObjectDisposedException.ThrowIf(disposed, this);
        if (IsWindowsIdentity)
        {
            throw new PlatformNotSupportedException("Windows signs in for the process identity. Use integrated security, or sign in with a username and password.");
        }

        SignedInSession? stale = null;
        while (true)
        {
            var current = await GetSessionAsync(stale, cancellationToken).ConfigureAwait(false);
            try
            {
                var ticket = await current.GetTicketAsync(service, cancellationToken).ConfigureAwait(false);
                if (ticket is null)
                {
                    // Another request replaced this session between the two calls.
                    continue;
                }

                // The domain can give a service shorter tickets than the sign-in, so they are checked as well.
                var soonest = DateTimeOffset.UtcNow + RenewalRetry;
                if (ticket.RenewAt > soonest)
                {
                    return ticket;
                }

                if (stale is not null || current.IsExtended)
                {
                    return new(ticket.Service, ticket.Token, ticket.SessionKey, ticket.ExpiresAt, soonest);
                }

                stale = current;
            }
            catch (KerberosProtocolException e) when (e.Error?.ErrorCode == KerberosErrorCode.KRB_AP_ERR_TKT_EXPIRED && stale is null)
            {
                stale = current;
            }
            catch (Exception e) when (Translate(e, current.Material, service) is { } translated)
            {
                if (translated.Failure != KerberosFailure.NoDomainController || stale is not null)
                {
                    throw translated;
                }

                // A new sign-in looks for a controller that still answers.
                stale = current;
            }
        }
    }

    /// <summary>The domain of the signed-in account, in upper case.</summary>
    internal async Task<string> GetRealmAsync(CancellationToken cancellationToken) =>
        (await GetSessionAsync(replace: null, cancellationToken).ConfigureAwait(false)).Material.Realm;

    /// <summary>Returns the domain's controllers in the order to try them, or none when the name is not a domain.</summary>
    internal async Task<IReadOnlyList<string>> FindControllersAsync(string domain, CancellationToken cancellationToken)
    {
        if (options.DomainControllers.Count > 0 && string.Equals(domain, await GetRealmAsync(cancellationToken).ConfigureAwait(false), StringComparison.OrdinalIgnoreCase))
        {
            return [.. options.DomainControllers.Select(c => c.Split(':')[0])];
        }

        var records = await Blocking.WaitFor(DnsQuery.QuerySrv($"_ldap._tcp.dc._msdcs.{domain}"), cancellationToken).ConfigureAwait(false);
        return [.. records.Where(r => r.Type == DnsRecordType.SRV).OrderBy(r => r.Priority).Select(r => r.Target.TrimEnd('.'))];
    }

    /// <summary>
    /// Runs work on local files. On Windows it runs as this account, unless <see cref="KerberosOptions.LocalFilesAsProcess"/> is set.
    /// Windows checks access when a file is opened, so the result of the work can be used afterwards.
    /// </summary>
    internal async Task<T> RunLocallyAsync<T>(Func<T> work, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows() || IsWindowsIdentity || options.LocalFilesAsProcess)
        {
            return work();
        }

        if (windowsToken is null)
        {
            // The domain checks the password first. That gives clear errors, and a wrong one is not tried a second time.
            await GetSessionAsync(replace: null, cancellationToken).ConfigureAwait(false);
            lock (windowsSync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                windowsToken ??= credential.SignInToWindows();
            }
        }

        return WindowsIdentity.RunImpersonated(windowsToken, work);
    }

    /// <summary>For callers that cannot await, such as SqlClient's sign-in callback.</summary>
    internal KerberosTicket GetTicket(string service) => Blocking.Run(() => GetTicketAsync(service));

    /// <summary>Forgets the tickets and closes the connections made with this context.</summary>
    public void Dispose()
    {
        Task<SignedInSession>? last;
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            last = session;
            session = null;
        }

        lock (windowsSync)
        {
            windowsToken?.Dispose();
        }

        Disposing?.Invoke();
        last?.ContinueWith(static t => t.Result.Retire(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
    }

    private async Task<SignedInSession> GetSessionAsync(SignedInSession? replace, CancellationToken cancellationToken)
    {
        Task<SignedInSession> task;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var isUsable = session is { IsFaulted: false, IsCanceled: false }
                && (!session.IsCompletedSuccessfully || (session.Result != replace && session.Result.RenewAt > DateTimeOffset.UtcNow));
            if (!isUsable)
            {
                if (rejection is { } rejected && rejected.Until > DateTimeOffset.UtcNow)
                {
                    throw new KerberosException(
                        rejected.Error.Failure,
                        $"{rejected.Error.Message} The password is not tried again until {rejected.Until.ToString("HH:mm:ss 'UTC'", CultureInfo.InvariantCulture)}, to avoid locking the account.",
                        rejected.Error);
                }

                var previous = session is { IsCompletedSuccessfully: true } ? session.Result : null;
                session = Task.Run(() => SignInCoreAsync(previous), CancellationToken.None);
            }

            task = session!;
        }

        // Callers share one sign-in, so one caller giving up must not cancel it for the rest.
        return await Blocking.WaitFor(task, cancellationToken).ConfigureAwait(false);
    }

    private async Task<SignedInSession> SignInCoreAsync(SignedInSession? previous)
    {
        var material = credential.Load();
        var client = CreateClient(material.Realm);
        try
        {
            if (options.DomainControllers.Count > 0)
            {
                client.Configuration.Realms[material.Realm].Kdc.Add(await FindControllerAsync().ConfigureAwait(false));
            }

            if (material.Credential is not null)
            {
                await client.Authenticate(material.Credential).ConfigureAwait(false);
            }
            else
            {
                await client.Cache.AddAsync(material.CachedSignIn!).ConfigureAwait(false);
            }

            var result = SignedInSession.Create(client, material);
            lock (sync)
            {
                rejection = null;
            }

            logger.LogInformation("Signed in to {Realm} as {Account}. The sign-in is valid until {ExpiresAt:u}.", material.Realm, material.Account, result.ExpiresAt);
            previous?.Retire();
            return result;
        }
        catch (Exception e)
        {
            var error = e as KerberosException ?? Translate(e, material, service: null);
            if (error?.Failure == KerberosFailure.NoDomainController)
            {
                // Kerberos.NET remembers failed lookups for minutes in static state, which would outlast a short outage.
                client.ResetConnections();
            }

            client.Dispose();
            if (error is null)
            {
                throw;
            }

            if (error.Failure == KerberosFailure.WrongPassword)
            {
                lock (sync)
                {
                    rejection = (error, DateTimeOffset.UtcNow + RejectedPasswordPause);
                }
            }

            if (error.Failure == KerberosFailure.NoDomainController && TryExtend(previous))
            {
                logger.LogWarning("The tickets of {Account} could not be replaced yet and stay in use until {ExpiresAt:u}: {Message}", material.Account, previous!.ExpiresAt, error.Message);
                return previous;
            }

            logger.LogError("Sign-in to {Realm} as {Account} failed: {Message}", material.Realm, material.Account, error.Message);
            throw error;
        }
    }

    private bool TryExtend(SignedInSession? previous)
    {
        lock (sync)
        {
            return previous?.TryExtend(RenewalRetry) == true;
        }
    }

    private KerberosClient CreateClient(string realm)
    {
        var config = Krb5Config.Default();
        var defaults = config.Defaults;
        defaults.DefaultRealm = realm;
        // Names go to the domain controller exactly as given. Rewriting them through DNS would let a DNS server pick the target.
        defaults.DnsCanonicalizeHostname = DnsCanonicalization.False;
        defaults.PrioritizeKdcByPing = false;
        defaults.AllowWeakCrypto = options.AllowRc4;
        if (options.TicketLifetime is { } lifetime)
        {
            defaults.TicketLifetime = lifetime;
        }

        EncryptionType[] allowed =
        [
            EncryptionType.AES256_CTS_HMAC_SHA1_96,
            EncryptionType.AES128_CTS_HMAC_SHA1_96,
            .. options.AllowRc4 ? [EncryptionType.RC4_HMAC_NT] : Array.Empty<EncryptionType>()
        ];
        foreach (var list in new[] { defaults.DefaultTicketEncTypes, defaults.DefaultTgsEncTypes, defaults.PermittedEncryptionTypes })
        {
            list.Clear();
            foreach (var type in allowed)
            {
                list.Add(type);
            }
        }

        defaults.DnsLookupKdc = options.DomainControllers.Count == 0;
        // The default of 30 attempts, at 2 seconds each, would hold a caller for a minute.
        return new KerberosClient(config, options.LoggerFactory) { MaximumRetries = 5 };
    }

    /// <summary>Returns the first listed controller that answers. Kerberos.NET would pick at random and can pick a dead one repeatedly.</summary>
    private async Task<string> FindControllerAsync()
    {
        Exception? failure = null;
        foreach (var controller in options.DomainControllers)
        {
            var colon = controller.LastIndexOf(':');
            var (host, port) = colon < 0 ? (controller, 88) : (controller[..colon], int.Parse(controller.AsSpan(colon + 1), CultureInfo.InvariantCulture));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var socket = new TcpClient();
            try
            {
                await socket.ConnectAsync(host, port, deadline.Token).ConfigureAwait(false);
                return controller;
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException)
            {
                failure = e;
            }
        }

        throw new KerberosException(
            KerberosFailure.NoDomainController,
            $"None of the configured domain controllers accepts connections: {string.Join(", ", options.DomainControllers)}.",
            failure);
    }

    /// <summary>Turns a library error into one that says what to fix. Returns null for errors that are not about Kerberos.</summary>
    [SuppressMessage("Style", "IDE0072", Justification = "Other codes use the default.")]
    private static KerberosException? Translate(Exception e, SignInMaterial material, string? service)
    {
        // The reason DNS failed is more useful than "connect failed", which wraps it.
        for (var inner = e; inner is not null; inner = inner.InnerException)
        {
            if (inner is KerberosException known)
            {
                return known;
            }
        }

        if (e is AggregateException { InnerException: { } first })
        {
            e = first;
        }

        if (e is KerberosTransportException or SocketException or TimeoutException or IOException)
        {
            return new(
                KerberosFailure.NoDomainController,
                $"No domain controller for {material.Realm} could be reached. Check that this machine uses the domain's DNS servers and can reach port 88. {e.Message}",
                e);
        }

        if (e is not KerberosProtocolException { Error: { } error })
        {
            return e is KerberosProtocolException or KerberosValidationException
                ? new(KerberosFailure.Other, $"Kerberos sign-in to {material.Realm} failed: {e.Message}", e)
                : null;
        }

        var (failure, message) = error.ErrorCode switch
        {
            KerberosErrorCode.KDC_ERR_C_PRINCIPAL_UNKNOWN =>
                (KerberosFailure.UnknownAccount, $"The domain {material.Realm} has no account '{material.Account}'."),
            KerberosErrorCode.KDC_ERR_PREAUTH_FAILED or KerberosErrorCode.KRB_AP_ERR_BAD_INTEGRITY when service is null =>
                (KerberosFailure.WrongPassword, $"The domain rejected the password or keytab of '{material.Account}'."),
            KerberosErrorCode.KDC_ERR_KEY_EXPIRED =>
                (KerberosFailure.PasswordExpired, $"The password of '{material.Account}' has expired or must be changed."),
            KerberosErrorCode.KDC_ERR_CLIENT_REVOKED or KerberosErrorCode.KDC_ERR_NAME_EXP =>
                (KerberosFailure.AccountDisabled, $"The account '{material.Account}' is disabled, locked or expired."),
            KerberosErrorCode.KRB_AP_ERR_SKEW =>
                (KerberosFailure.ClockSkew, "This machine's clock differs too much from the domain controller's. Kerberos allows 5 minutes."),
            KerberosErrorCode.KDC_ERR_S_PRINCIPAL_UNKNOWN =>
                (KerberosFailure.UnknownService, $"The domain {material.Realm} has no service named '{service}'. Use the server's own full DNS name, not an alias or IP address, or register that name (SPN) in the domain."),
            KerberosErrorCode.KDC_ERR_ETYPE_NOSUPP =>
                (KerberosFailure.NoSharedEncryption, $"'{service ?? material.Account}' has no AES keys. Enable AES for it in the domain and reset its password, or allow RC4."),
            KerberosErrorCode.KRB_AP_ERR_TKT_EXPIRED =>
                (KerberosFailure.TicketExpired, $"The tickets of '{material.Account}' have expired."),
            _ => (KerberosFailure.Other, $"The domain controller refused the request for {service ?? material.Account}: {error.ErrorCode}. {error.EText}".TrimEnd())
        };

        return new(failure, message, e);
    }

    private sealed class Scope(KerberosContext? previous) : IDisposable
    {
        private bool ended;

        public void Dispose()
        {
            if (!ended)
            {
                ended = true;
                Ambient.Value = previous;
            }
        }
    }
}
