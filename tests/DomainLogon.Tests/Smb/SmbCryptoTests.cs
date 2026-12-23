using System.Text;
using DomainLogon.Files.Protocol;

namespace DomainLogon.Tests.Smb;

public sealed class SmbCryptoTests
{
    // RFC 4493, section 4.
    private const string CmacMessage = "6bc1bee22e409f96e93d7e117393172aae2d8a571e03ac9c9eb76fac45af8e5130c81c46a35ce411e5fbc1191a0a52eff69f2445df4f9b17ad2b417be66c3710";

    [Theory]
    [InlineData(0, "bb1d6929e95937287fa37d129b756746")]
    [InlineData(16, "070a16b46b4d4144f79bdd9dd04a287c")]
    [InlineData(40, "dfa66747de9ae63030ca32611497c827")]
    [InlineData(64, "51f0bebf7e3b9d92fc49741779363cfe")]
    public void Cmac_matches_the_published_vectors(int length, string expected)
    {
        using var signer = new SmbSigner(Convert.FromHexString("2b7e151628aed2a6abf7158809cf4f3c"));
        var signature = new byte[16];

        signer.Sign(Convert.FromHexString(CmacMessage).AsSpan(0, length), signature);

        Assert.Equal(expected, Convert.ToHexStringLower(signature));
    }

    [Fact]
    public void Cmac_of_a_message_longer_than_one_chunk_matches_a_plain_calculation()
    {
        byte[] key = [.. Enumerable.Range(1, 16).Select(i => (byte)i)];
        byte[] message = [.. Enumerable.Range(0, 200_001).Select(i => (byte)(i * 7))];
        using var signer = new SmbSigner(key);
        var actual = new byte[16];

        signer.Sign(message, actual);

        Assert.Equal(ReferenceCmac(key, message), actual);
    }

    // The example keys of "SMB 2 and SMB 3 security: the anatomy of signing and cryptographic keys", for SMB 3.0.
    [Theory]
    [InlineData("SMB2AESCMAC\0", "SmbSign\0", "0B7E9C5CAC36C0F6EA9AB275298CEDCE")]
    [InlineData("SMB2AESCCM\0", "ServerIn \0", "FAD27796665B313EBB578F388632B4F7")]
    [InlineData("SMB2AESCCM\0", "ServerOut\0", "B0F0427F7CEB416D1D9DCC0CD4F99447")]
    public void Session_keys_match_the_published_example(string label, string context, string expected)
    {
        var sessionKey = Convert.FromHexString("7CD451825D0450D235424E44BA6E78CC");

        var key = SmbSessionKeys.Derive(sessionKey, Encoding.ASCII.GetBytes(label), Encoding.ASCII.GetBytes(context), 16);

        Assert.Equal(expected, Convert.ToHexString(key));
    }

    [Theory]
    [InlineData(SmbCipher.Aes128Ccm, 16)]
    [InlineData(SmbCipher.Aes128Gcm, 16)]
    [InlineData(SmbCipher.Aes256Ccm, 32)]
    [InlineData(SmbCipher.Aes256Gcm, 32)]
    internal void A_changed_encrypted_message_is_rejected(SmbCipher cipher, int keyLength)
    {
        var key = new byte[keyLength];
        using var sealer = new SmbSealer(cipher, key);
        using var opener = new SmbSealer(cipher, key);
        var packet = new byte[SmbSealer.HeaderLength + 100];
        var message = new byte[100];
        message[^1] = 42;

        sealer.Seal(message, packet, sessionId: 7);
        var changed = packet.ToArray();
        changed[^1] ^= 1;
        Assert.False(packet.AsSpan(SmbSealer.HeaderLength).SequenceEqual(message));
        opener.Open(packet);

        Assert.Equal(message, packet[SmbSealer.HeaderLength..]);
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => opener.Open(changed));
    }

    private static byte[] ReferenceCmac(byte[] key, byte[] message)
    {
        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = key;
        var subkey = Double(Double(aes.EncryptEcb(new byte[16], System.Security.Cryptography.PaddingMode.None)));
        byte[] padded = [.. message, 0x80, .. new byte[16 - (message.Length % 16) - 1]];
        for (var i = 0; i < 16; i++)
        {
            padded[padded.Length - 16 + i] ^= subkey[i];
        }

        return aes.EncryptCbc(padded, new byte[16], System.Security.Cryptography.PaddingMode.None)[^16..];

        static byte[] Double(byte[] value)
        {
            var result = new byte[16];
            for (var i = 0; i < 16; i++)
            {
                result[i] = (byte)((value[i] << 1) | (i < 15 ? value[i + 1] >> 7 : 0));
            }

            result[15] ^= (value[0] & 0x80) != 0 ? (byte)0x87 : (byte)0;
            return result;
        }
    }
}
