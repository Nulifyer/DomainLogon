using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Nulifyer.Kerberos.Smb.Protocol;

/// <summary>
/// Signs messages with AES-CMAC (RFC 4493), which .NET does not have. It is AES-CBC with a masked last block. Not thread-safe.
/// </summary>
internal sealed class SmbSigner : IDisposable
{
    public const int SignatureLength = 16;
    private const int Block = 16;
    private const int Chunk = 64 * 1024;

    private readonly Aes aes = Aes.Create();
    private readonly byte[] fullMask;
    private readonly byte[] paddedMask;

    public SmbSigner(ReadOnlySpan<byte> key)
    {
        aes.SetKey(key);
        fullMask = Double(aes.EncryptEcb(new byte[Block], PaddingMode.None));
        paddedMask = Double(fullMask);
    }

    /// <summary>Computes the signature of a message whose signature field is zero.</summary>
    public void Sign(ReadOnlySpan<byte> message, Span<byte> signature)
    {
        var lastLength = message.Length == 0 ? 0 : ((message.Length - 1) % Block) + 1;
        Span<byte> chain = stackalloc byte[Block];
        chain.Clear();

        var output = ArrayPool<byte>.Shared.Rent(Chunk);
        for (var rest = message[..^lastLength]; rest.Length > 0;)
        {
            var length = Math.Min(rest.Length, Chunk);
            aes.EncryptCbc(rest[..length], chain, output, PaddingMode.None);
            output.AsSpan(length - Block, Block).CopyTo(chain);
            rest = rest[length..];
        }

        ArrayPool<byte>.Shared.Return(output);

        Span<byte> last = stackalloc byte[Block];
        last.Clear();
        message[^lastLength..].CopyTo(last);
        if (lastLength < Block)
        {
            last[lastLength] = 0x80;
        }

        var mask = lastLength == Block ? fullMask : paddedMask;
        for (var i = 0; i < Block; i++)
        {
            last[i] ^= (byte)(mask[i] ^ chain[i]);
        }

        aes.EncryptEcb(last, signature, PaddingMode.None);
    }

    public void Dispose() => aes.Dispose();

    private static byte[] Double(byte[] value)
    {
        var number = BinaryPrimitives.ReadUInt128BigEndian(value);
        var isHighBitSet = (value[0] & 0x80) != 0;
        var result = new byte[Block];
        BinaryPrimitives.WriteUInt128BigEndian(result, (number << 1) ^ (isHighBitSet ? 0x87u : 0u));
        return result;
    }
}

/// <summary>Encrypts or decrypts messages in one direction. Not thread-safe.</summary>
internal sealed class SmbSealer : IDisposable
{
    public const int HeaderLength = 52;
    private const int TagOffset = 4;
    private const int NonceOffset = 20;

    private readonly AesGcm? gcm;
    private readonly AesCcm? ccm;
    private ulong counter;

    public SmbSealer(SmbCipher cipher, ReadOnlySpan<byte> key)
    {
        if (cipher is SmbCipher.Aes128Gcm or SmbCipher.Aes256Gcm)
        {
            gcm = new AesGcm(key, 16);
        }
        else
        {
            ccm = new AesCcm(key);
        }
    }

    /// <summary>Encrypts the message that follows a 52-byte header in <paramref name="packet"/>, and fills in the header.</summary>
    public void Seal(Span<byte> packet, ulong sessionId)
    {
        var header = packet[..HeaderLength];
        var message = packet[HeaderLength..];
        header.Clear();
        BinaryPrimitives.WriteUInt32BigEndian(header, 0xFD534D42);
        // A nonce must never repeat under one key. The key belongs to this session, so a counter is enough.
        BinaryPrimitives.WriteUInt64LittleEndian(header[NonceOffset..], ++counter);
        BinaryPrimitives.WriteInt32LittleEndian(header[36..], message.Length);
        header[42] = 1;
        BinaryPrimitives.WriteUInt64LittleEndian(header[44..], sessionId);

        var tag = header.Slice(TagOffset, 16);
        if (gcm is not null)
        {
            gcm.Encrypt(header.Slice(NonceOffset, 12), message, message, tag, header[NonceOffset..]);
        }
        else
        {
            ccm!.Encrypt(header.Slice(NonceOffset, 11), message, message, tag, header[NonceOffset..]);
        }
    }

    /// <summary>Decrypts in place. The message follows the 52-byte header.</summary>
    /// <exception cref="CryptographicException">The packet was changed or was not made with this key.</exception>
    public void Open(Span<byte> packet)
    {
        var header = packet[..HeaderLength];
        var message = packet[HeaderLength..];
        var tag = header.Slice(TagOffset, 16);
        if (gcm is not null)
        {
            gcm.Decrypt(header.Slice(NonceOffset, 12), message, tag, message, header[NonceOffset..]);
        }
        else
        {
            ccm!.Decrypt(header.Slice(NonceOffset, 11), message, tag, message, header[NonceOffset..]);
        }
    }

    public void Dispose()
    {
        gcm?.Dispose();
        ccm?.Dispose();
    }
}

/// <summary>The keys of one session, all derived from the Kerberos session key.</summary>
internal sealed class SmbSessionKeys : IDisposable
{
    public SmbSessionKeys(SmbDialect dialect, SmbCipher cipher, ReadOnlySpan<byte> kerberosKey, ReadOnlySpan<byte> handshakeHash)
    {
        // SMB uses 16 bytes of the key, except for the 256-bit ciphers.
        Span<byte> shortKey = stackalloc byte[16];
        shortKey.Clear();
        kerberosKey[..Math.Min(16, kerberosKey.Length)].CopyTo(shortKey);

        var isLatest = dialect == SmbDialect.Smb311;
        var signingKey = isLatest
            ? Derive(shortKey, "SMBSigningKey\0"u8, handshakeHash, 16)
            : Derive(shortKey, "SMB2AESCMAC\0"u8, "SmbSign\0"u8, 16);
        Outgoing = new(signingKey);
        Incoming = new(signingKey);

        if (cipher != SmbCipher.None)
        {
            var isLong = cipher is SmbCipher.Aes256Ccm or SmbCipher.Aes256Gcm;
            var source = isLong ? kerberosKey : shortKey;
            var length = isLong ? 32 : 16;
            Sealer = new(cipher, isLatest
                ? Derive(source, "SMBC2SCipherKey\0"u8, handshakeHash, length)
                : Derive(source, "SMB2AESCCM\0"u8, "ServerIn \0"u8, length));
            Opener = new(cipher, isLatest
                ? Derive(source, "SMBS2CCipherKey\0"u8, handshakeHash, length)
                : Derive(source, "SMB2AESCCM\0"u8, "ServerOut\0"u8, length));
        }
    }

    public SmbSigner Outgoing { get; }

    public SmbSigner Incoming { get; }

    /// <summary>Encrypts requests. Null when the server cannot encrypt.</summary>
    public SmbSealer? Sealer { get; }

    /// <summary>Decrypts responses. Null when the server cannot encrypt.</summary>
    public SmbSealer? Opener { get; }

    public void Dispose()
    {
        Outgoing.Dispose();
        Incoming.Dispose();
        Sealer?.Dispose();
        Opener?.Dispose();
    }

    internal static byte[] Derive(ReadOnlySpan<byte> key, ReadOnlySpan<byte> label, ReadOnlySpan<byte> context, int length)
    {
        using var derivation = new SP800108HmacCounterKdf(key, HashAlgorithmName.SHA256);
        return derivation.DeriveKey(label, context, length);
    }
}
