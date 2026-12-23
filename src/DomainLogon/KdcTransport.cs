using System.Buffers.Binary;
using System.Net.Sockets;
using Kerberos.NET.Dns;
using Kerberos.NET.Transport;
using Microsoft.Extensions.Logging;

namespace DomainLogon;

/// <summary>
/// Sends requests to domain controllers, each over a connection of its own. Tickets are cached, so there are few.
/// It replaces Kerberos.NET's transport, which reuses connections. Windows closes an idle one after 40 seconds, and Kerberos.NET
/// then waits 10 seconds for an answer that cannot come, and reports that the caller cancelled.
/// </summary>
internal sealed class KdcTransport : KerberosTransportBase
{
    private const int LargestResponse = 4 * 1024 * 1024;

    public KdcTransport(ILoggerFactory? logger)
        : base(logger) => Enabled = true;

    public override async Task<ReadOnlyMemory<byte>> SendMessage(string domain, ReadOnlyMemory<byte> req, CancellationToken cancellation)
    {
        Exception? failure = null;
        string? silent = null;
        for (var attempt = 0; attempt < MaximumAttempts; attempt++)
        {
            DnsRecord controller;
            try
            {
                controller = await LocatePreferredKdc(domain, "_kerberos._tcp").ConfigureAwait(false);
            }
            catch (KerberosTransportException) when (failure is not null)
            {
                // Every controller failed, and how is more useful than that none is left.
                break;
            }

            if (controller.Target == silent)
            {
                // It is the only one, and waiting for it again would only hold the caller longer.
                break;
            }

            try
            {
                return await ExchangeAsync(controller, req, cancellation).ConfigureAwait(false);
            }
            catch (Exception e) when (e is SocketException or IOException || (e is OperationCanceledException && !cancellation.IsCancellationRequested))
            {
                failure = e;
                if (e is OperationCanceledException)
                {
                    silent = controller.Target;
                    failure = new TimeoutException($"{controller.Target} did not answer in time.", e);
                }

                // Leaves it out for a while, so that the next attempt goes to another one if there is one.
                ClientRealmService.NegativeCache(controller);
            }
        }

        throw new KerberosTransportException(failure!.Message, failure);
    }

    private async Task<ReadOnlyMemory<byte>> ExchangeAsync(DnsRecord controller, ReadOnlyMemory<byte> request, CancellationToken cancellation)
    {
        using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(ConnectTimeout);
        await socket.ConnectAsync(controller.Target, controller.Port, deadline.Token).ConfigureAwait(false);

        deadline.CancelAfter(ReceiveTimeout);
        await using var stream = new NetworkStream(socket);
        var message = new byte[4 + request.Length];
        BinaryPrimitives.WriteInt32BigEndian(message, request.Length);
        request.CopyTo(message.AsMemory(4));
        await stream.WriteAsync(message, deadline.Token).ConfigureAwait(false);

        var prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, deadline.Token).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32BigEndian(prefix);
        if (length is < 1 or > LargestResponse)
        {
            throw new IOException($"{controller.Target} sent something that is not Kerberos.");
        }

        var response = new byte[length];
        await stream.ReadExactlyAsync(response, deadline.Token).ConfigureAwait(false);
        return response;
    }
}
