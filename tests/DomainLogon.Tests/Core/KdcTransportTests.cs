using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace DomainLogon.Tests.Core;

public sealed class KdcTransportTests
{
    [Fact]
    public async Task A_controller_that_hangs_up_is_reported_at_once()
    {
        using var controller = new FakeController(static client => client.Dispose());
        var watch = Stopwatch.StartNew();

        var error = await SignInAsync(controller);

        Assert.Equal(KerberosFailure.NoDomainController, error.Failure);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4), $"It took {watch.Elapsed}.");
    }

    [Fact]
    public async Task A_controller_that_never_answers_is_not_reported_as_a_cancellation()
    {
        using var controller = new FakeController(static _ => { });
        var watch = Stopwatch.StartNew();

        var error = await SignInAsync(controller);

        Assert.Equal(KerberosFailure.NoDomainController, error.Failure);
        Assert.Contains("did not answer in time", error.Message);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(9), $"It took {watch.Elapsed}, more than one wait.");
    }

    private static async Task<KerberosException> SignInAsync(FakeController controller)
    {
        using var context = new KerberosContext(
            KerberosCredential.FromPassword("corp.example", "svc-app", "secret"),
            new() { DomainControllers = [$"127.0.0.1:{controller.Port}"] });
        return await Assert.ThrowsAsync<KerberosException>(() => context.SignInAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>Accepts connections, reads one request from each, and does what the test wants instead of answering.</summary>
    private sealed class FakeController : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        // Without a reference, the garbage collector closes a connection that a test leaves open.
        private readonly ConcurrentBag<TcpClient> clients = [];

        public FakeController(Action<TcpClient> respond)
        {
            listener.Start();
            _ = AcceptAsync(respond);
        }

        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        public void Dispose()
        {
            listener.Dispose();
            foreach (var client in clients)
            {
                client.Dispose();
            }
        }

        private async Task AcceptAsync(Action<TcpClient> respond)
        {
            try
            {
                while (true)
                {
                    var client = await listener.AcceptTcpClientAsync();
                    clients.Add(client);
                    _ = Task.Run(async () =>
                    {
                        if (await client.GetStream().ReadAsync(new byte[4096]) > 0)
                        {
                            respond(client);
                        }
                    });
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                // The test is over.
            }
        }
    }
}
