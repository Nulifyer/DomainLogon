using System.Runtime.CompilerServices;

namespace Nulifyer.Kerberos.Smb.Protocol;

/// <summary>The connections of one Kerberos context, at most one for each server. Idle ones are closed.</summary>
internal sealed class SmbClient : IAsyncDisposable
{
    private static readonly ConditionalWeakTable<KerberosContext, SmbClient> Clients = [];

    private readonly KerberosContext context;
    private readonly SmbConnectionOptions options;
    private readonly Dictionary<string, Task<SmbConnection>> connections = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer idleTimer;
    private bool isDisposed;

    internal SmbClient(KerberosContext context, SmbConnectionOptions options)
    {
        this.context = context;
        this.options = options;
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

    /// <summary>Returns the client that all callers with this context share.</summary>
    public static SmbClient For(KerberosContext context) => Clients.GetValue(context, static created =>
    {
        var client = new SmbClient(created, SmbConnectionOptions.Default);
        created.Disposing += () => _ = client.DisposeAsync().AsTask();
        return client;
    });

    public async Task<SmbOpenFile> OpenAsync(
        SmbLocation location,
        SmbAccess access,
        FileShare share,
        SmbDisposition disposition,
        SmbCreateOptions createOptions,
        FileAttributes attributes,
        CancellationToken cancellationToken)
    {
        var connection = await GetConnectionAsync(location.Server, cancellationToken).ConfigureAwait(false);
        var tree = await connection.GetTreeAsync(location.Share, cancellationToken).ConfigureAwait(false);
        return await SmbOpenFile.OpenAsync(connection, tree, location, access, share, disposition, createOptions, attributes, cancellationToken).ConfigureAwait(false);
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
                task = Task.Run(() => SmbConnection.OpenAsync(server, context, options, CancellationToken.None), CancellationToken.None);
                connections[server] = task;
            }
            else if (task!.IsCompletedSuccessfully)
            {
                // Under the lock, so that it cannot be closed as idle before the caller uses it.
                task.Result.MarkUsed();
            }
        }

        // Callers share one attempt, so one giving up must not cancel it for the rest.
        return await task!.WaitAsync(cancellationToken).ConfigureAwait(false);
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
