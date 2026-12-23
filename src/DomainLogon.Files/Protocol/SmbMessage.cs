using System.Buffers;
using System.Buffers.Binary;

namespace DomainLogon.Files.Protocol;

/// <summary>
/// A request in a pooled buffer, with room in front for the length prefix. The buffer goes back when everyone who holds the request
/// has disposed it: whoever made it, and the sending thread.
/// </summary>
internal sealed class SmbRequest : IDisposable
{
    public const int HeaderLength = 64;
    private const int Prefix = 4;
    private int length;
    private int holders = 1;
    private byte[]? buffer;

    /// <param name="command">What to ask for.</param>
    /// <param name="structureSize">The size field at the start of every body. Odd sizes count one byte of variable data.</param>
    /// <param name="bodyLength">The length of the whole body, with its variable data.</param>
    public SmbRequest(SmbCommand command, ushort structureSize, int bodyLength)
    {
        Command = command;
        length = HeaderLength + bodyLength;
        buffer = ArrayPool<byte>.Shared.Rent(Prefix + length);
        // Data is copied in by the caller, so only the fixed part has to be cleared.
        buffer.AsSpan(0, Math.Min(buffer.Length, Prefix + HeaderLength + 128)).Clear();
        BinaryPrimitives.WriteUInt32BigEndian(Message, 0xFE534D42);
        BinaryPrimitives.WriteUInt16LittleEndian(Message[4..], HeaderLength);
        BinaryPrimitives.WriteUInt16LittleEndian(Message[12..], (ushort)command);
        BinaryPrimitives.WriteUInt16LittleEndian(Body, structureSize);
    }

    public SmbCommand Command { get; }

    /// <summary>Asks the server to resolve DFS links in the path.</summary>
    public bool IsDfs { get; init; }

    public Span<byte> Message => Buffer.AsSpan(Prefix, length);

    public Span<byte> Body => Message[HeaderLength..];

    private byte[] Buffer => buffer ?? throw new ObjectDisposedException(nameof(SmbRequest));

    /// <summary>Keeps the buffer for one more holder.</summary>
    public void Hold() => Interlocked.Increment(ref holders);

    /// <summary>Makes the body shorter than it was made for.</summary>
    public void SetBodyLength(int bodyLength) => length = HeaderLength + bodyLength;

    /// <summary>Returns a part of the body, also one that is not sent.</summary>
    public Memory<byte> GetBody(int start, int count) => Buffer.AsMemory(Prefix + HeaderLength + start, count);

    public void WriteHeader(SmbCredit credit, int creditRequest, ulong sessionId, uint treeId, ulong asyncId)
    {
        var header = Message;
        BinaryPrimitives.WriteUInt16LittleEndian(header[6..], (ushort)credit.Charge);
        BinaryPrimitives.WriteUInt16LittleEndian(header[14..], (ushort)creditRequest);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..], (uint)((IsDfs ? SmbHeaderFlags.Dfs : 0) | (asyncId != 0 ? SmbHeaderFlags.Async : 0)));
        BinaryPrimitives.WriteUInt64LittleEndian(header[24..], credit.MessageId);
        if (asyncId != 0)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(header[32..], asyncId);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(header[36..], treeId);
        }

        BinaryPrimitives.WriteUInt64LittleEndian(header[40..], sessionId);
        // A request that is sent again has its old signature here.
        header.Slice(48, SmbSigner.SignatureLength).Clear();
    }

    public void Sign(SmbSigner signer)
    {
        Message[16] |= (byte)SmbHeaderFlags.Signed;
        Span<byte> signature = stackalloc byte[SmbSigner.SignatureLength];
        signer.Sign(Message, signature);
        signature.CopyTo(Message[48..]);
    }

    /// <summary>Returns the bytes to send.</summary>
    public ReadOnlySpan<byte> GetPacket()
    {
        BinaryPrimitives.WriteInt32BigEndian(Buffer, length);
        return Buffer.AsSpan(0, Prefix + length);
    }

    /// <summary>Returns the bytes to send, encrypted, in a pooled buffer that the caller gives back. The request stays readable.</summary>
    public byte[] GetPacket(SmbSealer sealer, ulong sessionId, out int size)
    {
        size = Prefix + SmbSealer.HeaderLength + length;
        var packet = ArrayPool<byte>.Shared.Rent(size);
        BinaryPrimitives.WriteInt32BigEndian(packet, size - Prefix);
        sealer.Seal(Message, packet.AsSpan(Prefix, size - Prefix), sessionId);
        return packet;
    }

    public void Dispose()
    {
        if (Interlocked.Decrement(ref holders) == 0)
        {
            ArrayPool<byte>.Shared.Return(Interlocked.Exchange(ref buffer, null)!);
        }
    }
}

/// <summary>A response in a pooled buffer. The receiver disposes it.</summary>
internal sealed class SmbResponse(byte[] buffer, int start, int length) : IDisposable
{
    private byte[]? buffer = buffer;

    public NtStatus Status => (NtStatus)BinaryPrimitives.ReadUInt32LittleEndian(Message[8..]);

    public SmbCommand Command => (SmbCommand)BinaryPrimitives.ReadUInt16LittleEndian(Message[12..]);

    public int CreditsGranted => BinaryPrimitives.ReadUInt16LittleEndian(Message[14..]);

    public SmbHeaderFlags Flags => (SmbHeaderFlags)BinaryPrimitives.ReadUInt32LittleEndian(Message[16..]);

    public ulong MessageId => BinaryPrimitives.ReadUInt64LittleEndian(Message[24..]);

    public ulong AsyncId => BinaryPrimitives.ReadUInt64LittleEndian(Message[32..]);

    public uint TreeId => BinaryPrimitives.ReadUInt32LittleEndian(Message[36..]);

    public ulong SessionId => BinaryPrimitives.ReadUInt64LittleEndian(Message[40..]);

    public Span<byte> Message => (buffer ?? throw new ObjectDisposedException(nameof(SmbResponse))).AsSpan(start, length);

    public ReadOnlySpan<byte> Body => Message[SmbRequest.HeaderLength..];

    /// <summary>Returns the variable data that a response describes with an offset from the start of the message and a length.</summary>
    public ReadOnlySpan<byte> Data(int offset, int count)
    {
        // The numbers come from the server, so they are checked before use.
        if (count == 0)
        {
            return [];
        }

        return offset >= SmbRequest.HeaderLength && count > 0 && offset <= length - count
            ? Message.Slice(offset, count)
            : throw new SmbProtocolException("The server's response is malformed.");
    }

    /// <summary>Like <see cref="Data"/>, but usable until the response is disposed.</summary>
    public ReadOnlyMemory<byte> DataMemory(int offset, int count)
    {
        _ = Data(offset, count);
        return buffer.AsMemory(start + offset, count);
    }

    /// <summary>Returns a fixed-size body, or fails when the server sent less.</summary>
    public ReadOnlySpan<byte> FixedBody(int size) =>
        Body.Length >= size ? Body : throw new SmbProtocolException("The server's response is too short.");

    public bool IsSignedWith(SmbSigner signer)
    {
        if (!Flags.HasFlag(SmbHeaderFlags.Signed))
        {
            return false;
        }

        Span<byte> received = stackalloc byte[SmbSigner.SignatureLength];
        Span<byte> expected = stackalloc byte[SmbSigner.SignatureLength];
        var field = Message.Slice(48, SmbSigner.SignatureLength);
        field.CopyTo(received);
        field.Clear();
        signer.Sign(Message, expected);
        received.CopyTo(field);
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(received, expected);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref buffer, null) is { } rented)
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }
}

/// <summary>The server broke the protocol, or someone changed its messages. The connection cannot continue.</summary>
internal sealed class SmbProtocolException(string message, Exception? inner = null) : IOException(message, inner);
