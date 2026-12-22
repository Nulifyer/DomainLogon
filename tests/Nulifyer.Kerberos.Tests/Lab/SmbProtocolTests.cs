using System.Security.Cryptography;
using Nulifyer.Kerberos.Smb.Protocol;

namespace Nulifyer.Kerberos.Tests.Lab;

/// <summary>Reaches every dialect and cipher, which the public API chooses by itself.</summary>
[Trait("Category", LabEnvironment.Category)]
public sealed class SmbProtocolTests
{
    private const string SignedShare = "data";
    private const string EncryptedShare = "secure";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [LabTheory]
    [InlineData(SmbDialect.Smb300, SmbCipher.Aes128Ccm)]
    [InlineData(SmbDialect.Smb302, SmbCipher.Aes128Ccm)]
    [InlineData(SmbDialect.Smb311, SmbCipher.Aes128Ccm)]
    [InlineData(SmbDialect.Smb311, SmbCipher.Aes128Gcm)]
    [InlineData(SmbDialect.Smb311, SmbCipher.Aes256Ccm)]
    [InlineData(SmbDialect.Smb311, SmbCipher.Aes256Gcm)]
    internal async Task Files_survive_a_round_trip_with_every_variant(SmbDialect dialect, SmbCipher cipher)
    {
        using var context = LabEnvironment.SignIn();
        await using var client = new SmbClient(context, new() { Dialects = [dialect], Ciphers = [cipher] });

        foreach (var share in new[] { SignedShare, EncryptedShare })
        {
            var expected = RandomNumberGenerator.GetBytes(3_000_001);
            await using var file = await CreateTemporaryAsync(client, share);
            await file.WriteAsync(0, expected, Cancellation);
            var actual = new byte[expected.Length + 10];

            Assert.Equal(expected.Length, await file.ReadAsync(0, actual, Cancellation));
            Assert.Equal(expected, actual[..expected.Length]);
        }

        var connection = await client.GetConnectionAsync(LabEnvironment.FileServer, Cancellation);
        Assert.Equal((dialect, cipher), (connection.Dialect, connection.Cipher));
        Assert.Equal(1, connection.SignInCount);
    }

    [LabFact]
    public async Task Many_requests_share_one_connection()
    {
        using var context = LabEnvironment.SignIn();
        await using var client = new SmbClient(context, SmbConnectionOptions.Default);

        await Task.WhenAll(Enumerable.Range(0, 200).Select(async i =>
        {
            await using var file = await CreateTemporaryAsync(client, i % 2 == 0 ? SignedShare : EncryptedShare);
            var expected = RandomNumberGenerator.GetBytes(100_000);
            await file.WriteAsync(0, expected, Cancellation);
            var actual = new byte[expected.Length];
            await file.ReadAsync(0, actual, Cancellation);
            Assert.Equal(expected, actual);
        }));

        Assert.Equal(1, (await client.GetConnectionAsync(LabEnvironment.FileServer, Cancellation)).SignInCount);
    }

    [LabFact]
    public async Task Cancelled_requests_do_not_break_the_connection()
    {
        using var context = LabEnvironment.SignIn();
        await using var client = new SmbClient(context, SmbConnectionOptions.Default);
        await using var file = await CreateTemporaryAsync(client, SignedShare);
        var data = new byte[8_000_000];

        for (var i = 0; i < 50; i++)
        {
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(i % 10));
            await file.WriteAsync(0, data, cancellation.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await ((Task)file.ReadAsync(0, data, cancellation.Token)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        await file.WriteAsync(0, new byte[] { 1, 2, 3 }, Cancellation);
        Assert.False((await client.GetConnectionAsync(LabEnvironment.FileServer, Cancellation)).IsClosed);
    }

    [LabFact]
    public async Task Idle_connections_are_closed_and_replaced()
    {
        using var context = LabEnvironment.SignIn();
        await using var client = new SmbClient(context, new() { IdleTimeout = TimeSpan.FromSeconds(1) });
        var first = await client.GetConnectionAsync(LabEnvironment.FileServer, Cancellation);

        await Task.Delay(TimeSpan.FromSeconds(3), Cancellation);
        var second = await client.GetConnectionAsync(LabEnvironment.FileServer, Cancellation);

        Assert.True(first.IsClosed);
        Assert.NotSame(first, second);
    }

    [LabFact]
    [Trait("Speed", "Slow")]
    public async Task An_open_file_survives_the_end_of_its_ticket()
    {
        using var context = LabEnvironment.SignIn(new() { TicketLifetime = LabEnvironment.ShortestLifetime });
        await using var client = new SmbClient(context, SmbConnectionOptions.Default);
        await using var busy = await CreateTemporaryAsync(client, SignedShare);
        await using var idle = await CreateTemporaryAsync(client, EncryptedShare);
        await idle.WriteAsync(0, new byte[] { 1, 2, 3 }, Cancellation);
        var connection = await client.GetConnectionAsync(LabEnvironment.FileServer, Cancellation);

        // One file is used all the time and the other rests past the end of the first ticket.
        var data = new byte[100_000];
        for (var end = DateTime.UtcNow + LabEnvironment.ShortestLifetime + TimeSpan.FromSeconds(10); DateTime.UtcNow < end;)
        {
            await busy.WriteAsync(0, data, Cancellation);
            await Task.Delay(10, Cancellation);
        }

        var actual = new byte[3];
        await idle.ReadAsync(0, actual, Cancellation);

        Assert.Equal([1, 2, 3], actual);
        Assert.True(connection.SignInCount > 1);
        Assert.False(connection.IsClosed);
    }

    [LabFact]
    [Trait("Speed", "Slow")]
    public async Task A_connection_that_rested_past_the_end_of_its_ticket_signs_in_again()
    {
        using var context = LabEnvironment.SignIn(new() { TicketLifetime = LabEnvironment.ShortestLifetime });
        await using var client = new SmbClient(context, SmbConnectionOptions.Default);
        await using var file = await CreateTemporaryAsync(client, SignedShare);

        await Task.Delay(LabEnvironment.ShortestLifetime + TimeSpan.FromSeconds(10), Cancellation);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => file.WriteAsync(i, new byte[] { 1 }, Cancellation)));

        Assert.Equal(2, file.Connection.SignInCount);
    }

    private static Task<SmbOpenFile> CreateTemporaryAsync(SmbClient client, string share) => client.OpenAsync(
        new(LabEnvironment.FileServer, share, $"{Guid.NewGuid():N}.tmp"),
        SmbAccess.GenericRead | SmbAccess.GenericWrite | SmbAccess.Delete,
        FileShare.None,
        SmbDisposition.Create,
        SmbCreateOptions.NonDirectory | SmbCreateOptions.DeleteOnClose,
        FileAttributes.Normal,
        Cancellation);
}
