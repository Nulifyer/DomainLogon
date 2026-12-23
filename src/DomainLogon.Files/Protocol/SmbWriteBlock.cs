using System.Buffers.Binary;

namespace DomainLogon.Files.Protocol;

/// <summary>
/// Data to write, collected inside the request that carries it, so that it is copied only once between the caller and the network.
/// Signing changes only the header and encrypting makes a new packet, so the same block can be sent again.
/// </summary>
/// <param name="start">Where the data belongs in the file.</param>
/// <param name="capacity">How much fits.</param>
internal sealed class SmbWriteBlock(long start, int capacity) : IDisposable
{
    private const int DataOffset = 48;
    private readonly SmbRequest request = new(SmbCommand.Write, 49, DataOffset + capacity);

    public long Start => start;

    public int Count { get; private set; }

    public int Free => capacity - Count;

    /// <summary>The data, also the part that did not fit the credit.</summary>
    public ReadOnlyMemory<byte> Data => request.GetBody(DataOffset, Count);

    public void Add(ReadOnlySpan<byte> data)
    {
        data.CopyTo(request.GetBody(DataOffset + Count, Free).Span);
        Count += data.Length;
    }

    /// <summary>Returns the request for the first bytes of the block. It keeps the buffer until it is sent, even when the block is disposed.</summary>
    public SmbRequest GetRequest(ReadOnlySpan<byte> file, int length)
    {
        request.SetBodyLength(DataOffset + length);
        var body = request.Body;
        BinaryPrimitives.WriteUInt16LittleEndian(body[2..], SmbRequest.HeaderLength + DataOffset);
        BinaryPrimitives.WriteInt32LittleEndian(body[4..], length);
        BinaryPrimitives.WriteInt64LittleEndian(body[8..], start);
        file.CopyTo(body[16..]);
        request.Hold();
        return request;
    }

    public void Dispose() => request.Dispose();
}
