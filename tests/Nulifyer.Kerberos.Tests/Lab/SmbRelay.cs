using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Nulifyer.Kerberos.Tests.Lab;

/// <summary>Stands between the client and a file server, and can change, hold back or cut off what the server says.</summary>
internal sealed class SmbRelay : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly string server;
    private readonly List<TcpClient> clients = [];

    public SmbRelay(string server)
    {
        this.server = server;
        listener.Start();
        _ = AcceptAsync();
    }

    public IPEndPoint Address => (IPEndPoint)listener.LocalEndpoint;

    public int ConnectionCount { get; private set; }

    /// <summary>Gets each message of the server, starting at its SMB header, and may change it. False holds it back.</summary>
    public Func<byte[], bool> OnResponse { get; set; } = static _ => true;

    public void CutOff()
    {
        lock (clients)
        {
            clients.ForEach(static c => c.Dispose());
            clients.Clear();
        }
    }

    public void Dispose()
    {
        listener.Dispose();
        CutOff();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await listener.AcceptTcpClientAsync();
                var upstream = new TcpClient();
                await upstream.ConnectAsync(server, 445);
                ConnectionCount++;
                lock (clients)
                {
                    clients.AddRange([client, upstream]);
                }

                _ = ForwardAsync(client, upstream, static _ => true);
                _ = ForwardAsync(upstream, client, message => OnResponse(message));
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            // The test is over.
        }
    }

    private static async Task ForwardAsync(TcpClient from, TcpClient to, Func<byte[], bool> inspect)
    {
        try
        {
            var (source, target) = (from.GetStream(), to.GetStream());
            var prefix = new byte[4];
            while (true)
            {
                await source.ReadExactlyAsync(prefix);
                var message = new byte[BinaryPrimitives.ReadInt32BigEndian(prefix)];
                await source.ReadExactlyAsync(message);
                if (inspect(message))
                {
                    await target.WriteAsync((byte[])[.. prefix, .. message]);
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            from.Dispose();
            to.Dispose();
        }
    }
}
