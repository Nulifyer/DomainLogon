using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Kerberos.NET.Dns;

namespace Nulifyer.Kerberos;

/// <summary>
/// Looks up DNS SRV records, which .NET cannot do and which name a domain's controllers.
/// It asks the servers in <c>/etc/resolv.conf</c> over UDP, and over TCP when an answer does not fit.
/// </summary>
internal sealed class SrvResolver(Func<IReadOnlyList<IPEndPoint>> servers, TimeSpan timeout) : IKerberosDnsQuery
{
    private const int SrvType = 33;
    private const int NameNotFound = 3;

    public static SrvResolver Default { get; } = new(() => ReadServers("/etc/resolv.conf"), TimeSpan.FromSeconds(3));

    public async Task<IReadOnlyCollection<DnsRecord>> Query(string query, DnsRecordType type)
    {
        var targets = await LookupAsync(query, CancellationToken.None).ConfigureAwait(false);
        return [.. targets.Select(t => new DnsRecord
        {
            Name = query,
            Type = DnsRecordType.SRV,
            Target = t.Host,
            Port = t.Port,
            Priority = t.Priority,
            // Kerberos.NET ignores the priority and tries the lowest weight first, so the priority goes there.
            Weight = t.Priority,
            TimeToLive = t.TimeToLive
        })];
    }

    /// <summary>Returns the records in the order they should be tried, or none when the name does not exist.</summary>
    public async Task<IReadOnlyList<SrvTarget>> LookupAsync(string name, CancellationToken cancellationToken)
    {
        var id = (ushort)RandomNumberGenerator.GetInt32(ushort.MaxValue + 1);
        var query = BuildQuery(id, name);
        Exception? failure = null;
        var asked = servers();

        foreach (var server in asked)
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                deadline.CancelAfter(timeout);

                var response = await AskUdpAsync(server, id, query, deadline.Token).ConfigureAwait(false);
                if ((response[2] & 0x02) != 0)
                {
                    response = await AskTcpAsync(server, query, deadline.Token).ConfigureAwait(false);
                }

                var code = response[3] & 0x0F;
                if (code is 0 or NameNotFound)
                {
                    return Parse(response, query.Length);
                }

                failure = new InvalidOperationException($"DNS server {server.Address} answered with error {code}.");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                failure = new TimeoutException($"DNS server {server.Address} did not answer within {timeout.TotalSeconds:0} seconds.");
            }
            catch (Exception e) when (e is SocketException or IOException or InvalidDataException)
            {
                failure = e;
            }
        }

        throw new KerberosException(
            KerberosFailure.NoDomainController,
            $"The DNS lookup of '{name}' failed. {failure?.Message ?? "No DNS server is configured."}",
            failure);
    }

    internal static byte[] BuildQuery(ushort id, string name)
    {
        var message = new MemoryStream();
        // ID, recursion desired, one question.
        message.Write([(byte)(id >> 8), (byte)id, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0]);
        foreach (var label in name.TrimEnd('.').Split('.'))
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            if (bytes.Length is 0 or > 63)
            {
                throw new ArgumentException($"'{name}' is not a valid DNS name.", nameof(name));
            }

            message.WriteByte((byte)bytes.Length);
            message.Write(bytes);
        }

        message.Write([0, 0, SrvType, 0, 1]);
        return message.ToArray();
    }

    internal static IReadOnlyList<SrvTarget> Parse(ReadOnlySpan<byte> message, int answersStart)
    {
        try
        {
            var records = new List<SrvTarget>();
            var count = BinaryPrimitives.ReadUInt16BigEndian(message[6..]);
            var position = answersStart;
            for (var i = 0; i < count; i++)
            {
                ReadName(message, ref position);
                var type = BinaryPrimitives.ReadUInt16BigEndian(message[position..]);
                var timeToLive = BinaryPrimitives.ReadUInt32BigEndian(message[(position + 4)..]);
                var length = BinaryPrimitives.ReadUInt16BigEndian(message[(position + 8)..]);
                var data = position + 10;
                if (type == SrvType)
                {
                    var target = data + 6;
                    records.Add(new(
                        ReadName(message, ref target),
                        BinaryPrimitives.ReadUInt16BigEndian(message[(data + 4)..]),
                        BinaryPrimitives.ReadUInt16BigEndian(message[data..]),
                        BinaryPrimitives.ReadUInt16BigEndian(message[(data + 2)..]),
                        (int)Math.Min(timeToLive, int.MaxValue)));
                }

                position = data + length;
            }

            // Lower priority first; within one priority, a weighted random order spreads the load.
            return [.. records.OrderBy(r => r.Priority).ThenByDescending(r => (r.Weight + 1) * Random.Shared.NextDouble())];
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            throw new InvalidDataException("The DNS server sent a malformed answer.", e);
        }
    }

    internal static IReadOnlyList<IPEndPoint> ReadServers(string path)
    {
        var found = new List<IPEndPoint>();
        if (File.Exists(path))
        {
            foreach (var line in File.ReadLines(path))
            {
                var words = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (words is ["nameserver", var address, ..] && IPAddress.TryParse(address, out var parsed))
                {
                    found.Add(new(parsed, 53));
                }
            }
        }

        // The C library uses the local machine when the file names no server.
        return found.Count > 0 ? found : [new(IPAddress.Loopback, 53)];
    }

    private static async Task<byte[]> AskUdpAsync(IPEndPoint server, ushort id, byte[] query, CancellationToken cancellationToken)
    {
        // Connecting makes the socket drop packets from any other address.
        using var socket = new Socket(server.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        await socket.ConnectAsync(server, cancellationToken).ConfigureAwait(false);
        await socket.SendAsync(query, cancellationToken).ConfigureAwait(false);

        var buffer = new byte[4096];
        while (true)
        {
            var length = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
            var isAnswer = length >= query.Length
                && BinaryPrimitives.ReadUInt16BigEndian(buffer) == id
                && (buffer[2] & 0x80) != 0
                && buffer.AsSpan(12, query.Length - 12).SequenceEqual(query.AsSpan(12));
            if (isAnswer)
            {
                return buffer[..length];
            }
        }
    }

    private static async Task<byte[]> AskTcpAsync(IPEndPoint server, byte[] query, CancellationToken cancellationToken)
    {
        using var socket = new Socket(server.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync(server, cancellationToken).ConfigureAwait(false);
        await using var stream = new NetworkStream(socket);
        await stream.WriteAsync((byte[])[(byte)(query.Length >> 8), (byte)query.Length, .. query], cancellationToken).ConfigureAwait(false);

        var prefix = new byte[2];
        await stream.ReadExactlyAsync(prefix, cancellationToken).ConfigureAwait(false);
        var response = new byte[BinaryPrimitives.ReadUInt16BigEndian(prefix)];
        await stream.ReadExactlyAsync(response, cancellationToken).ConfigureAwait(false);
        return response.Length >= query.Length ? response : throw new InvalidDataException("The DNS server sent a truncated answer.");
    }

    private static string ReadName(ReadOnlySpan<byte> message, ref int position)
    {
        var name = new StringBuilder();
        var cursor = position;
        var jumps = 0;
        while (message[cursor] != 0)
        {
            var length = message[cursor];
            if ((length & 0xC0) == 0xC0)
            {
                if (jumps++ == 0)
                {
                    position = cursor + 2;
                }

                // Compression pointers can form a loop in a hostile answer.
                if (jumps > 32)
                {
                    throw new InvalidDataException("The DNS server sent a malformed answer.");
                }

                cursor = ((length & 0x3F) << 8) | message[cursor + 1];
                continue;
            }

            if (name.Length > 0)
            {
                name.Append('.');
            }

            name.Append(Encoding.ASCII.GetString(message.Slice(cursor + 1, length)));
            cursor += length + 1;
        }

        if (jumps == 0)
        {
            position = cursor + 1;
        }

        return name.ToString();
    }
}

internal readonly record struct SrvTarget(string Host, int Port, int Priority, int Weight, int TimeToLive);
