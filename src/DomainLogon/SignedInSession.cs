using Kerberos.NET;
using Kerberos.NET.Client;
using Kerberos.NET.Transport;

namespace DomainLogon;

/// <summary>
/// The tickets from one sign-in. A new sign-in makes a new session, so requests that are still running keep the one they started with.
/// </summary>
internal sealed class SignedInSession
{
    private readonly KerberosClient client;
    private readonly Dictionary<string, Task<ApplicationSessionContext>> requests = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock sync = new();
    private int running;
    private bool retired;

    private SignedInSession(KerberosClient client, SignInMaterial material, DateTimeOffset expiresAt)
    {
        this.client = client;
        Material = material;
        ExpiresAt = expiresAt;
        RenewAt = GetRenewTime(DateTimeOffset.UtcNow, expiresAt);
    }

    public SignInMaterial Material { get; }

    public DateTimeOffset ExpiresAt { get; }

    public DateTimeOffset RenewAt { get; private set; }

    /// <summary>True once these tickets are used past their renewal time because no controller answers.</summary>
    public bool IsExtended { get; private set; }

    public static SignedInSession Create(KerberosClient client, SignInMaterial material)
    {
        var expiresAt = client.Cache.GetCacheItem<KerberosClientCacheEntry>($"krbtgt/{material.Realm}").EndTime;
        return expiresAt > DateTimeOffset.UtcNow
            ? new(client, material, expiresAt)
            : throw new KerberosException(KerberosFailure.TicketExpired, $"The ticket cache of '{material.Account}' holds no valid sign-in. The tool that maintains it must refresh it.");
    }

    /// <summary>Keeps using these tickets a little longer, unless they are about to expire.</summary>
    public bool TryExtend(TimeSpan time)
    {
        var until = DateTimeOffset.UtcNow + time;
        if (until >= ExpiresAt)
        {
            return false;
        }

        RenewAt = until;
        IsExtended = true;
        return true;
    }

    /// <summary>Returns null when the session was already replaced and freed.</summary>
    public async Task<KerberosTicket?> GetTicketAsync(string service, CancellationToken cancellationToken)
    {
        lock (sync)
        {
            if (retired && running == 0)
            {
                return null;
            }

            running++;
        }

        try
        {
            var context = await RequestAsync(service, cancellationToken).ConfigureAwait(false);
            var entry = client.Cache.GetCacheItem<KerberosClientCacheEntry>(service);
            var expiresAt = entry.EndTime == default ? ExpiresAt : entry.EndTime;
            return new(service, context.ApReq.EncodeGssApi(), context.SessionKey.KeyValue, expiresAt, GetRenewTime(entry.StartTime ?? entry.AuthTime, expiresAt));
        }
        catch (Exception e) when (e is AggregateException or KerberosTransportException)
        {
            // Without this, controllers that failed once are skipped until their DNS records expire.
            client.ResetConnections();
            throw;
        }
        finally
        {
            Release();
        }
    }

    /// <summary>Frees the session once no request uses it.</summary>
    public void Retire()
    {
        lock (sync)
        {
            retired = true;
            running++;
        }

        Release();
    }

    /// <summary>10 minutes before the end, or halfway through a ticket that lives less than 20 minutes.</summary>
    internal static DateTimeOffset GetRenewTime(DateTimeOffset issuedAt, DateTimeOffset expiresAt)
    {
        var half = (expiresAt - issuedAt) / 2;
        var margin = TimeSpan.FromMinutes(10);
        return expiresAt - (half < margin ? half : margin);
    }

    private async Task<ApplicationSessionContext> RequestAsync(string service, CancellationToken cancellationToken)
    {
        Task<ApplicationSessionContext>? request = null;
        lock (sync)
        {
            if (!client.Cache.GetCacheItem<KerberosClientCacheEntry>(service).IsValid()
                && (!requests.TryGetValue(service, out request) || request.IsCompleted))
            {
                // All callers wait for one request to the domain controller. It keeps the session even when they all give up.
                running++;
                requests[service] = request = Blocking.RunOnThread(async () =>
                {
                    try
                    {
                        return await client.GetServiceTicket(new RequestServiceTicket { ServicePrincipalName = service }, CancellationToken.None).ConfigureAwait(false);
                    }
                    finally
                    {
                        Release();
                    }
                });
            }
        }

        if (request is not null)
        {
            await Blocking.WaitFor(request, cancellationToken).ConfigureAwait(false);
        }

        // The ticket is in the cache now. Each caller needs a message of its own that proves it.
        return await Blocking.WaitFor(client.GetServiceTicket(new RequestServiceTicket { ServicePrincipalName = service }, cancellationToken)).ConfigureAwait(false);
    }

    private void Release()
    {
        bool isLast;
        lock (sync)
        {
            isLast = --running == 0 && retired;
        }

        if (isLast)
        {
            client.Dispose();
        }
    }
}
