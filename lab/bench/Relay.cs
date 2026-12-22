using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

/// <summary>Passes connections on to a file server and holds everything back for a while, like a longer network path.</summary>
internal static class Relay
{
    public static void Run(string server, double delay)
    {
        using var listener = new TcpListener(IPAddress.Any, 445);
        listener.Start();
        Console.WriteLine("ready");
        while (true)
        {
            var client = listener.AcceptSocket();
            var target = new Socket(SocketType.Stream, ProtocolType.Tcp);
            target.Connect(server, 445);
            client.NoDelay = target.NoDelay = true;
            Pass(client, target, delay);
            Pass(target, client, delay);
        }
    }

    private static void Pass(Socket from, Socket to, double delay)
    {
        // Large enough for what a fast path can hold in 10 ms.
        var queue = new BlockingCollection<(byte[] Data, int Length, long Due)>(4096);
        new Thread(() =>
        {
            try
            {
                while (true)
                {
                    var data = new byte[64 * 1024];
                    var length = from.Receive(data);
                    queue.Add((data, length, Stopwatch.GetTimestamp() + (long)(delay * Stopwatch.Frequency / 1000)));
                    if (length == 0)
                    {
                        return;
                    }
                }
            }
            catch (SocketException)
            {
                queue.Add(([], 0, 0));
            }
        }) { IsBackground = true }.Start();
        new Thread(() =>
        {
            foreach (var (data, length, due) in queue.GetConsumingEnumerable())
            {
                // A sleep is too coarse for the last part.
                while (Stopwatch.GetTimestamp() is var now && now < due)
                {
                    if (due - now > Stopwatch.Frequency / 500)
                    {
                        Thread.Sleep(1);
                    }
                    else
                    {
                        Thread.SpinWait(20);
                    }
                }

                if (length == 0)
                {
                    to.Dispose();
                    return;
                }

                try
                {
                    to.Send(data.AsSpan(0, length));
                }
                catch (SocketException)
                {
                    return;
                }
            }
        }) { IsBackground = true }.Start();
    }
}
