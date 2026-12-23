using DomainLogon.Files.Protocol;

namespace DomainLogon.Tests.Smb;

public sealed class SmbWriteBlockTests
{
    private static readonly byte[] File = [.. Enumerable.Range(1, 16).Select(i => (byte)i)];

    [Fact]
    public void A_block_can_be_sent_again_and_keeps_what_did_not_fit()
    {
        using var block = new SmbWriteBlock(start: 500, capacity: 1000);
        var data = new byte[700];
        Random.Shared.NextBytes(data);
        block.Add(data.AsSpan(0, 300));
        block.Add(data.AsSpan(300));
        using var signer = new SmbSigner(new byte[16]);

        var first = Send(300);
        var second = Send(300);

        Assert.Equal(300, block.Free);
        Assert.Equal(first, second);
        Assert.Equal(data[..300], first[^300..]);
        Assert.Equal(data, block.Data.ToArray());
        Assert.Equal(data, Send(700)[^700..]);

        byte[] Send(int length)
        {
            using var request = block.GetRequest(File, length);
            request.WriteHeader(new(7, 1), 1, 2, 3, 0);
            request.Sign(signer);
            return request.GetPacket().ToArray();
        }
    }

    [Fact]
    public void The_sending_thread_can_still_use_a_block_that_its_stream_gave_up()
    {
        var block = new SmbWriteBlock(start: 0, capacity: 100_000);
        block.Add(Enumerable.Repeat((byte)7, 100_000).ToArray());
        var request = block.GetRequest(File, 100_000);

        block.Dispose();

        // If the buffer had gone back to the pool, this would get it and change it.
        System.Buffers.ArrayPool<byte>.Shared.Rent(100_112).AsSpan().Clear();
        Assert.Equal(100_000, request.GetPacket()[^100_000..].Count((byte)7));
        request.Dispose();
        Assert.Throws<ObjectDisposedException>(() => request.GetPacket().Length);
    }
}
