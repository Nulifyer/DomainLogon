using System.Buffers.Binary;
using System.Text;
using Nulifyer.Kerberos.Smb.Protocol;

namespace Nulifyer.Kerberos.Tests.Smb;

public sealed class SmbReferralTests
{
    private const string Path = @"\corp.test\files\team\a.txt";

    [Theory]
    [InlineData(2, 22)]
    [InlineData(3, 34)]
    [InlineData(4, 34)]
    public void Targets_are_read_in_order(int version, int size)
    {
        var referral = SmbReferral.Parse(Path, Build(version, size, @"\corp.test\files\team".Length, 600, @"\FS01\team", @"\fs02.corp.test\team"));

        Assert.Equal(@"\corp.test\files\team", referral.Prefix);
        Assert.Equal([@"\FS01\team", @"\fs02.corp.test\team"], referral.Targets);
        Assert.InRange((referral.ExpiresAt - DateTimeOffset.UtcNow).TotalSeconds, 590, 600);
    }

    [Theory]
    [InlineData(@"\corp.test\files\team", true)]
    [InlineData(@"\CORP.test\Files\team\b", true)]
    [InlineData(@"\corp.test\files\teams", false)]
    [InlineData(@"\corp.test\files", false)]
    public void It_covers_what_lies_below_the_link(string path, bool expected)
    {
        var referral = SmbReferral.Parse(Path, Build(4, 34, @"\corp.test\files\team".Length, 600, @"\FS01\team"));

        Assert.Equal(expected, referral.Covers(path));
    }

    [Fact]
    public void Every_truncated_answer_is_refused()
    {
        var data = Build(4, 34, 10, 600, @"\FS01\team");

        for (var length = 0; length < data.Length; length++)
        {
            Assert.Throws<SmbProtocolException>(() => SmbReferral.Parse(Path, data.AsSpan(0, length)));
        }
    }

    private static byte[] Build(int version, int size, int consumed, int seconds, params string[] targets)
    {
        var data = new byte[8 + (size * targets.Length)];
        BinaryPrimitives.WriteUInt16LittleEndian(data, (ushort)(consumed * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), (ushort)targets.Length);
        for (var i = 0; i < targets.Length; i++)
        {
            var start = 8 + (size * i);
            var entry = data.AsSpan(start);
            BinaryPrimitives.WriteUInt16LittleEndian(entry, (ushort)version);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], (ushort)size);
            BinaryPrimitives.WriteInt32LittleEndian(entry[(version == 2 ? 12 : 8)..], seconds);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[(version == 2 ? 20 : 16)..], (ushort)(data.Length - start));
            data = [.. data, .. Encoding.Unicode.GetBytes(targets[i]), 0, 0];
        }

        return data;
    }
}
