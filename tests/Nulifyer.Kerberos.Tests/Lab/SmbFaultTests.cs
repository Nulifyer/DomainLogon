using System.Diagnostics;
using Nulifyer.Kerberos.Smb.Protocol;

namespace Nulifyer.Kerberos.Tests.Lab;

/// <summary>What happens when the network fails, or when something in it changes the messages.</summary>
[Trait("Category", LabEnvironment.Category)]
public sealed class SmbFaultTests : IDisposable
{
    private const int Negotiate = 0;
    private const int Create = 5;
    private const int Read = 8;

    private readonly KerberosContext context = LabEnvironment.SignIn();
    private readonly SmbRelay relay = new(LabEnvironment.FileServer);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        relay.Dispose();
        context.Dispose();
    }

    [LabTheory]
    [InlineData("data")]
    [InlineData("secure")]
    public async Task Changed_data_never_reaches_the_caller(string share)
    {
        await using var client = Connect();
        await using var file = await CreateTemporaryAsync(client, share);
        await file.WriteAsync(0, new byte[1000], Cancellation);
        relay.OnResponse = static message =>
        {
            message[^1] ^= 1;
            return true;
        };

        var error = await Assert.ThrowsAsync<IOException>(() => file.ReadAsync(0, new byte[1000], Cancellation));

        Assert.IsType<SmbProtocolException>(error.InnerException);
        Assert.True(file.Connection.IsClosed);
    }

    [LabTheory]
    [InlineData(SmbDialect.Smb300, 4)] // The dialect, 3.0.2 to 3.0.
    [InlineData(SmbDialect.Smb302, 24)] // The capabilities, among them encryption.
    [InlineData(SmbDialect.Smb311, 8)] // The server's ID. In SMB 3.1.1, every bit counts.
    internal async Task Weaker_settings_cannot_be_forced(SmbDialect dialect, int offset)
    {
        await using var client = Connect(new() { Dialects = dialect == SmbDialect.Smb311 ? [dialect] : [SmbDialect.Smb300, SmbDialect.Smb302] });
        relay.OnResponse = message =>
        {
            if (Command(message) == Negotiate)
            {
                message[64 + offset] ^= offset switch { 4 => 0x02, 24 => 0x40, _ => 0x01 };
            }

            return true;
        };

        var error = await Assert.ThrowsAnyAsync<IOException>(() => CreateTemporaryAsync(client, "data"));
        Assert.True(error is SmbProtocolException || error.InnerException is SmbProtocolException, error.ToString());
    }

    [LabFact]
    public async Task A_lost_connection_fails_open_files_at_once_and_is_replaced()
    {
        await using var client = Connect();
        await using var file = await CreateTemporaryAsync(client, "data");
        await file.WriteAsync(0, new byte[1000], Cancellation);
        relay.OnResponse = message => Command(message) != Read;
        var read = file.ReadAsync(0, new byte[1000], Cancellation);
        var watch = Stopwatch.StartNew();

        relay.CutOff();

        await Assert.ThrowsAsync<IOException>(() => read);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        await using var next = await CreateTemporaryAsync(client, "data");
        Assert.Equal(2, relay.ConnectionCount);
    }

    [LabFact]
    public async Task Opening_a_file_survives_a_connection_that_just_broke()
    {
        await using var client = Connect();
        await (await CreateTemporaryAsync(client, "data")).DisposeAsync();
        relay.OnResponse = message =>
        {
            if (Command(message) == Create && relay.ConnectionCount == 1)
            {
                relay.CutOff();
                return false;
            }

            return true;
        };

        await using var file = await client.OpenAsync(new(LabEnvironment.FileServer, "data", "hello.txt"), SmbAccess.ReadData, FileShare.Read, SmbDisposition.Open, SmbCreateOptions.NonDirectory, 0, Cancellation);

        Assert.Equal(2, relay.ConnectionCount);
    }

    [LabFact]
    public async Task A_silent_server_is_given_up_after_the_time_limit()
    {
        await using var client = Connect(new() { ResponseTimeout = TimeSpan.FromSeconds(1) });
        await using var file = await CreateTemporaryAsync(client, "data");
        await file.WriteAsync(0, new byte[1000], Cancellation);
        relay.OnResponse = static _ => false;

        var error = await Assert.ThrowsAsync<IOException>(() => file.ReadAsync(0, new byte[1000], Cancellation));

        Assert.Contains("did not answer within 1 seconds", error.Message);
    }

    // The command of a message, or -1 when it is encrypted.
    private static int Command(byte[] message) => message[0] == 0xFE ? message[12] : -1;

    private static Task<SmbOpenFile> CreateTemporaryAsync(SmbClient client, string share) => client.OpenAsync(
        new(LabEnvironment.FileServer, share, $"{Guid.NewGuid():N}.tmp"),
        SmbAccess.GenericRead | SmbAccess.GenericWrite | SmbAccess.Delete,
        FileShare.None,
        SmbDisposition.Create,
        SmbCreateOptions.NonDirectory | SmbCreateOptions.DeleteOnClose,
        FileAttributes.Normal,
        Cancellation);

    private SmbClient Connect(SmbConnectionOptions? options = null) =>
        new(context, (options ?? SmbConnectionOptions.Default) with { Relay = relay.Address });
}
