using System.Runtime.CompilerServices;

namespace DomainLogon.Files.Protocol;

/// <summary>The connections of one Kerberos context, at most one for each server. Idle ones are closed.</summary>
internal sealed class SmbClient : IAsyncDisposable
{
    // DFS links can lead to links. More than this is a loop.
    private const int MaxHops = 8;

    private static readonly ConditionalWeakTable<KerberosContext, SmbClient> Clients = [];

    private readonly KerberosContext context;
    private readonly SmbConnectionOptions options;
    private readonly Dictionary<string, Task<SmbConnection>> connections = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<SmbReferral> referrals = [];
    private readonly Timer idleTimer;
    private volatile bool isDisposed;

    internal SmbClient(KerberosContext context, SmbConnectionOptions options)
    {
        this.context = context;
        this.options = options;
        Budget = TransferBudget.For(context.Options);
        // The timer must not keep a forgotten client alive.
        var self = new WeakReference<SmbClient>(this);
        idleTimer = new Timer(_ =>
        {
            if (self.TryGetTarget(out var client))
            {
                client.CloseIdle();
            }
        }, null, options.IdleTimeout / 4, options.IdleTimeout / 4);
    }

    /// <summary>What the open files of this client may hold in buffers.</summary>
    public TransferBudget Budget { get; }

    /// <summary>Returns the client that all callers with this context share.</summary>
    public static SmbClient For(KerberosContext context) => Clients.GetValue(context, static created =>
    {
        var client = new SmbClient(created, SmbConnectionOptions.Default);
        created.Disposing += () => _ = client.DisposeAsync().AsTask();
        return client;
    });

    /// <summary>Opens a file wherever it is, following DFS links.</summary>
    public async Task<SmbOpenFile> OpenAsync(
        SmbLocation requested,
        SmbAccess access,
        FileShare share,
        SmbDisposition disposition,
        SmbCreateOptions createOptions,
        FileAttributes attributes,
        CancellationToken cancellationToken)
    {
        // Doing these twice gives the same result, so they can be repeated when the connection broke and it is unclear whether they ran.
        var isRepeatable = disposition != SmbDisposition.Create && !createOptions.HasFlag(SmbCreateOptions.DeleteOnClose);
        var location = requested;
        for (var hops = 0; ; hops++)
        {
            location = await FollowReferralsAsync(location, cancellationToken).ConfigureAwait(false);
            var connection = await GetConnectionAsync(location.Server, cancellationToken).ConfigureAwait(false);
            try
            {
                var tree = await connection.GetTreeAsync(location.Share, cancellationToken).ConfigureAwait(false);
                return await SmbOpenFile.OpenAsync(connection, tree, location, requested, access, share, disposition, createOptions, attributes, cancellationToken).ConfigureAwait(false);
            }
            catch (SmbPathNotCoveredException) when (hops < MaxHops)
            {
                await AskForReferralAsync(connection, location.DfsPath, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException) when (isRepeatable && hops == 0 && connection.IsClosed && !isDisposed)
            {
                // The server or the network ended the connection. The next round makes a new one.
            }
        }
    }

    /// <summary>Returns where a path that need not exist really is. Its folder must exist.</summary>
    public async Task<SmbLocation> ResolveAsync(SmbLocation location, CancellationToken cancellationToken)
    {
        var end = location.Path.LastIndexOf('\\');
        if (location.Path.Length == 0)
        {
            return location;
        }

        var parent = location with { Path = end < 0 ? "" : location.Path[..end] };
        await using var folder = await OpenAsync(parent, SmbAccess.ReadAttributes, FileShare.ReadWrite | FileShare.Delete, SmbDisposition.Open, SmbCreateOptions.Directory, 0, cancellationToken).ConfigureAwait(false);
        return folder.Location.Append(location.Path[(end + 1)..]);
    }

    public async Task<SmbConnection> GetConnectionAsync(string server, CancellationToken cancellationToken)
    {
        Task<SmbConnection>? task;
        lock (connections)
        {
            ObjectDisposedException.ThrowIf(isDisposed, context);
            var isUsable = connections.TryGetValue(server, out task)
                && !task.IsFaulted && !task.IsCanceled
                && !(task.IsCompletedSuccessfully && task.Result.IsClosed);
            if (!isUsable)
            {
                task = Blocking.RunOnThread(() => SmbConnection.OpenAsync(server, context, options, CancellationToken.None));
                connections[server] = task;
            }
            else if (task!.IsCompletedSuccessfully)
            {
                // Under the lock, so that it cannot be closed as idle before the caller uses it.
                task.Result.MarkUsed();
            }
        }

        // Callers share one attempt, so one giving up must not cancel it for the rest.
        return await Blocking.WaitFor(task!, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        Task<SmbConnection>[] open;
        lock (connections)
        {
            isDisposed = true;
            open = [.. connections.Values];
            connections.Clear();
        }

        await idleTimer.DisposeAsync().ConfigureAwait(false);
        foreach (var task in open)
        {
            await CloseAsync(task).ConfigureAwait(false);
        }
    }

    /// <summary>Replaces the part of the path that a known referral covers, and asks a domain controller when the path starts with a domain.</summary>
    private async Task<SmbLocation> FollowReferralsAsync(SmbLocation location, CancellationToken cancellationToken)
    {
        for (var hops = 0; hops < MaxHops; hops++)
        {
            var path = location.DfsPath;
            if (FindReferral(path) is { } referral)
            {
                location = SmbLocation.FromDfsPath(await ChooseTargetAsync(referral, cancellationToken).ConfigureAwait(false) + path[referral.Prefix.Length..]);
            }
            else if (await FindDomainAsync(location.Server, cancellationToken).ConfigureAwait(false) is { } domain)
            {
                await AskDomainAsync(domain, location, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                return location;
            }
        }

        throw new IOException($"The DFS links in '{location}' lead to too many other links.");
    }

    private SmbReferral? FindReferral(string path)
    {
        lock (referrals)
        {
            referrals.RemoveAll(static r => r.ExpiresAt < DateTimeOffset.UtcNow);
            // Links can lie below a namespace that has a referral of its own, so the longest match is the right one.
            return referrals.Where(r => r.Covers(path)).MaxBy(r => r.Prefix.Length);
        }
    }

    /// <summary>Returns the first target whose server answers. The server lists them in order of preference.</summary>
    private async Task<string> ChooseTargetAsync(SmbReferral referral, CancellationToken cancellationToken)
    {
        if (referral.Targets.Count == 1)
        {
            return referral.Targets[0];
        }

        IOException? failure = null;
        foreach (var target in referral.Targets)
        {
            try
            {
                await GetConnectionAsync(SmbLocation.FromDfsPath(target).Server, cancellationToken).ConfigureAwait(false);
                if (failure is not null)
                {
                    // Otherwise every file would wait for the unreachable servers again.
                    Remember(referral with { Targets = [target, .. referral.Targets.Where(t => t != target)] });
                }

                return target;
            }
            catch (IOException e)
            {
                failure = e;
            }
        }

        throw new IOException($@"None of the servers behind the DFS path '\{referral.Prefix}' can be reached. {failure?.Message}", failure);
    }

    /// <summary>Returns the DNS name of the domain when the first part of a path names one instead of a server.</summary>
    private async Task<string?> FindDomainAsync(string name, CancellationToken cancellationToken)
    {
        lock (connections)
        {
            if (connections.ContainsKey(name))
            {
                return null;
            }
        }

        string realm;
        try
        {
            realm = await context.GetRealmAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (KerberosException e)
        {
            throw new IOException($@"Could not sign in to \\{name}. {e.Message}", e);
        }

        // The short name of a domain is nearly always the first part of its DNS name.
        return string.Equals(name, realm, StringComparison.OrdinalIgnoreCase) || string.Equals(name, realm.Split('.')[0], StringComparison.OrdinalIgnoreCase)
            ? realm.ToLowerInvariant()
            : null;
    }

    private async Task AskDomainAsync(string domain, SmbLocation location, CancellationToken cancellationToken)
    {
        Exception? failure = null;
        try
        {
            foreach (var controller in await context.FindControllersAsync(domain, cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    var connection = await GetConnectionAsync(controller, cancellationToken).ConfigureAwait(false);
                    await AskForReferralAsync(connection, $@"\{location.Server}\{location.Share}", cancellationToken).ConfigureAwait(false);
                    return;
                }
                catch (IOException e)
                {
                    failure = e;
                }
            }
        }
        catch (KerberosException e)
        {
            failure = e;
        }

        throw new IOException($@"The domain {domain} has no DFS namespace '\\{location.Server}\{location.Share}', or it could not be read. {failure?.Message}", failure);
    }

    private async Task AskForReferralAsync(SmbConnection connection, string path, CancellationToken cancellationToken)
    {
        var tree = await connection.GetTreeAsync("IPC$", cancellationToken).ConfigureAwait(false);
        using var response = await connection.IoControlAsync(tree, SmbReferral.GetReferrals, SmbReferral.BuildRequest(path), SmbReferral.MaxResponse, cancellationToken).ConfigureAwait(false);
        SmbError.ThrowIfFailed(response.Status, '\\' + path);
        var referral = SmbReferral.Parse(path, SmbConnection.ReadIoControlOutput(response));
        // A target inside its own prefix would be followed forever.
        if (referral.Targets.Count == 0 || referral.Prefix.Length == 0 || referral.Targets.Any(referral.Covers))
        {
            throw new IOException($@"The server {connection.Server} knows no target for the DFS path '\{path}'.");
        }

        Remember(referral);
    }

    private void Remember(SmbReferral referral)
    {
        lock (referrals)
        {
            referrals.RemoveAll(r => string.Equals(r.Prefix, referral.Prefix, StringComparison.OrdinalIgnoreCase));
            referrals.Add(referral);
        }
    }

    private static async Task CloseAsync(Task<SmbConnection> task)
    {
        await ((Task)task).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (task.IsCompletedSuccessfully)
        {
            await task.Result.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void CloseIdle()
    {
        lock (connections)
        {
            foreach (var (server, task) in connections.Where(c => c.Value.IsCompletedSuccessfully && c.Value.Result.IsIdle).ToList())
            {
                connections.Remove(server);
                _ = CloseAsync(task);
            }
        }
    }
}
