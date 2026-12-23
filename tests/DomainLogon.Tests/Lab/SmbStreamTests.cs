using System.Reflection;
using System.Security.Cryptography;
using DomainLogon.Files;
using DomainLogon.Files.Backends;
using DomainLogon.Files.Protocol;

namespace DomainLogon.Tests.Lab;

/// <summary>Streams that have several requests on their way when something goes wrong.</summary>
[Trait("Category", LabEnvironment.Category)]
public sealed class SmbStreamTests : IDisposable
{
    private const int Read = 8;
    private const int Write = 9;

    private readonly KerberosContext context = LabEnvironment.SignIn(new() { TicketLifetime = LabEnvironment.ShortestLifetime });
    private readonly SmbRelay relay = new(LabEnvironment.FileServer);
    private readonly SmbClient client;

    public SmbStreamTests() => client = new(context, SmbConnectionOptions.Default with { Relay = relay.Address });

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        relay.Dispose();
        context.Dispose();
    }

    [LabFact]
    public async Task A_failed_write_fails_a_later_call_and_every_call_after_it()
    {
        var file = await CreateAsync("data");
        var stream = Open(file);
        await stream.WriteAsync(new byte[1000], Cancellation);

        // The server refuses everything about a file that is closed.
        await file.DisposeAsync();

        await Assert.ThrowsAnyAsync<IOException>(() => stream.FlushAsync(Cancellation));
        await Assert.ThrowsAnyAsync<IOException>(() => stream.FlushAsync(Cancellation));
        await Assert.ThrowsAnyAsync<IOException>(async () => await stream.WriteAsync(new byte[1000], Cancellation));
        // The caller knows already.
        await stream.DisposeAsync();
        Assert.Equal(0, client.Budget.Used);
    }

    [LabFact]
    public async Task Closing_reports_a_write_that_failed()
    {
        var file = await CreateAsync("data");
        var stream = Open(file);
        await stream.WriteAsync(new byte[1000], Cancellation);
        await file.DisposeAsync();

        await Assert.ThrowsAnyAsync<IOException>(async () => await stream.DisposeAsync());
        Assert.Equal(0, client.Budget.Used);
    }

    [LabTheory]
    [InlineData("data")]
    [InlineData("secure")]
    public async Task Cancelled_calls_lose_nothing_of_the_others(string share)
    {
        var expected = RandomNumberGenerator.GetBytes(20_000_000);
        await using var file = await CreateAsync(share);
        await using var stream = Open(file);
        var cancelled = 0;
        for (var i = 0; i < 40; i++)
        {
            var part = expected.AsMemory(i * 500_000, 500_000);
            while (!await TryAsync(token => stream.WriteAsync(part, token)))
            {
                cancelled++;
            }
        }

        await stream.FlushAsync(Cancellation);
        stream.Position = 0;
        var actual = new byte[expected.Length];
        for (var total = 0; total < actual.Length;)
        {
            var count = 0;
            while (!await TryAsync(async token => count = await stream.ReadAsync(actual.AsMemory(total, Math.Min(300_000, actual.Length - total)), token)))
            {
                cancelled++;
            }

            Assert.NotEqual(0, count);
            total += count;
        }

        Assert.True(expected.AsSpan().SequenceEqual(actual));
        Assert.NotEqual(0, cancelled);
        Assert.False(file.Connection.IsClosed);

        static async Task<bool> TryAsync(Func<CancellationToken, ValueTask> action)
        {
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMicroseconds(Random.Shared.Next(3000)));
            try
            {
                await action(cancellation.Token);
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }
    }

    [LabFact]
    public async Task A_cancelled_call_leaves_earlier_data_on_its_way()
    {
        await using var file = await CreateAsync("data");
        await using var stream = Open(file);
        using var answers = new ManualResetEventSlim();
        relay.OnResponse = message => message[12] != Write || answers.Wait(TimeSpan.FromSeconds(30));
        await stream.WriteAsync(new byte[400_000], Cancellation);

        for (var i = 0; i < 5; i++)
        {
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream.FlushAsync(cancellation.Token));
        }

        var flush = stream.FlushAsync(Cancellation);
        await Task.Delay(300, Cancellation);
        Assert.False(flush.IsCompleted);
        answers.Set();
        await flush;
    }

    [LabTheory]
    [InlineData(FileShare.Read, 1)]
    [InlineData(FileShare.ReadWrite, 2)]
    public async Task A_cancelled_read_stays_on_its_way_unless_others_may_write(FileShare share, int expectedReads)
    {
        var location = new SmbLocation(LabEnvironment.FileServer, "data", $"{Guid.NewGuid():N}.tmp");
        await using var owner = await OpenAsync(location, SmbDisposition.Create, SmbCreateOptions.DeleteOnClose);
        await owner.WriteAsync(0, new byte[1000], Cancellation);
        await using var stream = new SmbFileStream(
            await OpenAsync(location, SmbDisposition.Open, SmbCreateOptions.None),
            new() { Access = FileAccess.Read, Share = share },
            client.Budget);
        using var answers = new ManualResetEventSlim();
        var reads = 0;
        relay.OnResponse = message =>
        {
            reads += message[12] == Read ? 1 : 0;
            return answers.Wait(TimeSpan.FromSeconds(30));
        };

        using (var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await stream.ReadExactlyAsync(new byte[1000], cancellation.Token));
        }

        await WaitUntilAsync(() => reads == 1);
        var write = owner.WriteAsync(0, new byte[] { 7 }, Cancellation);
        answers.Set();
        await write;
        var data = new byte[1000];

        await stream.ReadExactlyAsync(data, Cancellation);

        Assert.Equal(expectedReads, reads);
        Assert.Equal(share == FileShare.Read ? 0 : 7, data[0]);
    }

    [LabFact]
    public async Task A_cancelled_read_returns_what_has_arrived()
    {
        var expected = RandomNumberGenerator.GetBytes(5_000_000);
        var location = new SmbLocation(LabEnvironment.FileServer, "data", $"{Guid.NewGuid():N}.tmp");
        await using var owner = await OpenAsync(location, SmbDisposition.Create, SmbCreateOptions.DeleteOnClose);
        await owner.WriteAsync(0, expected, Cancellation);
        await using var stream = new SmbFileStream(
            await OpenAsync(location, SmbDisposition.Open, SmbCreateOptions.None),
            new() { Access = FileAccess.Read, Share = FileShare.Read },
            client.Budget);
        using var answers = new ManualResetEventSlim();
        var actual = new byte[expected.Length];
        // The rest of the first part stays here. More can be on its way, but not the whole file.
        await stream.ReadExactlyAsync(actual.AsMemory(0, 1), Cancellation);
        relay.OnResponse = message => message[12] != Read || answers.Wait(TimeSpan.FromSeconds(30));

        int count;
        using (var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(1)))
        {
            count = await stream.ReadAsync(actual.AsMemory(1), cancellation.Token);
        }

        Assert.InRange(count, 1, expected.Length - 2);
        answers.Set();
        await stream.ReadExactlyAsync(actual.AsMemory(1 + count), Cancellation);
        Assert.True(expected.AsSpan().SequenceEqual(actual));
    }

    [LabFact]
    public async Task Data_for_the_same_place_is_sent_in_order()
    {
        await using var file = await CreateAsync("data");
        await using var stream = Open(file);
        using var answers = new ManualResetEventSlim();
        relay.OnResponse = message => message[12] != Write || answers.Wait(TimeSpan.FromSeconds(30));
        await stream.WriteAsync(new byte[400_000], Cancellation);

        stream.Position = 0;
        var second = stream.WriteAsync(new byte[] { 7 }, Cancellation).AsTask();
        await Task.Delay(300, Cancellation);
        Assert.False(second.IsCompleted);
        answers.Set();
        await second;

        stream.Position = 0;
        Assert.Equal(7, stream.ReadByte());
        Assert.Equal(0, stream.ReadByte());
    }

    [LabFact]
    public async Task A_reader_asks_for_the_next_parts_before_it_needs_them()
    {
        await using var file = await CreateAsync("data");
        await using var stream = Open(file);
        await stream.WriteAsync(new byte[3_000_000], Cancellation);
        await stream.FlushAsync(Cancellation);
        var answers = 0;
        relay.OnResponse = message =>
        {
            answers += message[12] == Read ? 1 : 0;
            return true;
        };

        stream.Position = 0;
        await stream.ReadExactlyAsync(new byte[10], Cancellation);
        await WaitUntilAsync(() => answers > 1);

        // Jumping around in a file gets only what was asked for.
        stream.Position = 2_000_000;
        await stream.ReadExactlyAsync(new byte[10], Cancellation);
        await Task.Delay(200, Cancellation);
        answers = 0;
        for (var i = 1; i <= 5; i++)
        {
            stream.Position = i * 400_000;
            await stream.ReadExactlyAsync(new byte[10], Cancellation);
        }

        await Task.Delay(200, Cancellation);
        Assert.Equal(5, answers);
    }

    [LabFact]
    public async Task A_reader_that_lets_others_write_does_not_read_ahead()
    {
        var location = new SmbLocation(LabEnvironment.FileServer, "data", $"{Guid.NewGuid():N}.tmp");
        await using var owner = await OpenAsync(location, SmbDisposition.Create, SmbCreateOptions.DeleteOnClose);
        await owner.WriteAsync(0, new byte[2_000_000], Cancellation);
        await using var stream = new SmbFileStream(
            await OpenAsync(location, SmbDisposition.Open, SmbCreateOptions.None),
            new() { Access = FileAccess.Read, Share = FileShare.ReadWrite },
            client.Budget);

        await stream.ReadExactlyAsync(new byte[1000], Cancellation);
        await stream.ReadExactlyAsync(new byte[300_000], Cancellation);
        await Task.Delay(200, Cancellation);
        // Right after the two parts that hold what was read.
        await owner.WriteAsync(500_000, new byte[] { 7 }, Cancellation);
        stream.ReadExactly(new byte[500_000 - 301_000]);

        Assert.Equal(7, stream.ReadByte());
    }

    [LabFact]
    public async Task Callers_that_block_do_not_hold_up_callers_that_wait()
    {
        // A web app often opens a file synchronously and then sends it asynchronously. If the second part held something
        // that the first needs, all free threads would be blocked, and this would take a minute instead of a second.
        var files = new DomainFileSystem(context);
        var path = $@"\\{LabEnvironment.FileServer}\data\{Guid.NewGuid():N}.tmp";
        var expected = RandomNumberGenerator.GetBytes(1_000_000);
        await files.File.WriteAllBytesAsync(path, expected, Cancellation);

        var all = Task.WhenAll(Enumerable.Range(0, 400).Select(_ => Task.Run(async () =>
        {
            await using var stream = files.File.OpenRead(path);
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy, Cancellation);
            Assert.True(expected.AsSpan().SequenceEqual(copy.ToArray()));
        }, Cancellation)));

        await all.WaitAsync(TimeSpan.FromSeconds(20), Cancellation);
        await files.File.DeleteAsync(path, Cancellation);
    }

    [LabFact]
    public async Task A_lost_connection_ends_a_stream_without_leaving_memory_reserved()
    {
        await using var file = await CreateAsync("data");
        var stream = Open(file);
        relay.OnResponse = static message => message[12] != Write;
        var write = stream.WriteAsync(new byte[20_000_000], Cancellation).AsTask();
        await Task.Delay(200, Cancellation);
        Assert.False(write.IsCompleted);

        relay.CutOff();

        await Assert.ThrowsAsync<IOException>(() => write);
        await stream.DisposeAsync();
        Assert.Equal(0, client.Budget.Used);
    }

    [LabFact]
    [Trait("Speed", "Slow")]
    public async Task Requests_on_their_way_are_sent_again_when_the_ticket_has_ended()
    {
        var expected = RandomNumberGenerator.GetBytes(10_000_000);
        await using var signed = await CreateAsync("data");
        await using var encrypted = await CreateAsync("secure");
        await using var written = await CreateAsync("data");
        await using var writtenEncrypted = await CreateAsync("secure");
        await signed.WriteAsync(0, expected, Cancellation);
        await encrypted.WriteAsync(0, expected, Cancellation);
        // Only a file that was not empty when it was opened is read ahead.
        await using var reader = await OpenAsync(signed.Location, SmbDisposition.Open, SmbCreateOptions.None);
        await using var encryptedReader = await OpenAsync(encrypted.Location, SmbDisposition.Open, SmbCreateOptions.None);

        // Normally the client signs in again in time. Without that, the server refuses what is on its way.
        var renewAt = typeof(SmbConnection).GetField("renewAt", BindingFlags.Instance | BindingFlags.NonPublic)!;
        renewAt.SetValue(signed.Connection, DateTimeOffset.MaxValue);
        await Task.Delay(LabEnvironment.ShortestLifetime + TimeSpan.FromSeconds(10), Cancellation);
        await Task.WhenAll(ReadAsync(reader), ReadAsync(encryptedReader), WriteAsync(written), WriteAsync(writtenEncrypted));

        Assert.Equal(2, signed.Connection.SignInCount);
        await Task.WhenAll(ReadAsync(written), ReadAsync(writtenEncrypted));

        async Task ReadAsync(SmbOpenFile file)
        {
            // The streams are not closed, because that would close the files.
            var stream = new SmbFileStream(file, new() { Access = FileAccess.Read }, client.Budget);
            var actual = new byte[expected.Length];
            await stream.ReadExactlyAsync(actual, Cancellation);
            Assert.True(expected.AsSpan().SequenceEqual(actual));
        }

        async Task WriteAsync(SmbOpenFile file)
        {
            var stream = Open(file);
            await stream.WriteAsync(expected, Cancellation);
            await stream.FlushAsync(Cancellation);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(20, Cancellation);
        }

        Assert.True(condition());
    }

    private SmbFileStream Open(SmbOpenFile file) => new(file, new() { Mode = FileMode.Create, Access = FileAccess.ReadWrite, Share = FileShare.None }, client.Budget);

    private Task<SmbOpenFile> CreateAsync(string share) =>
        OpenAsync(new(LabEnvironment.FileServer, share, $"{Guid.NewGuid():N}.tmp"), SmbDisposition.Create, SmbCreateOptions.DeleteOnClose);

    private Task<SmbOpenFile> OpenAsync(SmbLocation location, SmbDisposition disposition, SmbCreateOptions options) => client.OpenAsync(
        location,
        SmbAccess.GenericRead | SmbAccess.GenericWrite | (options.HasFlag(SmbCreateOptions.DeleteOnClose) ? SmbAccess.Delete : 0),
        FileShare.ReadWrite | FileShare.Delete,
        disposition,
        SmbCreateOptions.NonDirectory | options,
        FileAttributes.Normal,
        Cancellation);
}
