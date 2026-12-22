using System.Buffers.Binary;
using System.Text;
using Nulifyer.Kerberos.Smb.Protocol;

namespace Nulifyer.Kerberos.Tests.Smb;

/// <summary>Directory listings from a hostile or broken server.</summary>
public sealed class SmbOpenFileTests
{
    [Fact]
    public void Entries_are_read_without_the_folder_itself()
    {
        byte[] page = [.. Entry(".", isLast: false), .. Entry("..", isLast: false), .. Entry("a.txt", isLast: false), .. Entry("b.txt", isLast: true)];

        Assert.Equal(["a.txt", "b.txt"], SmbOpenFile.ReadEntries(page).Select(e => e.Name));
    }

    [Theory]
    [InlineData(@"..\a.txt")]
    [InlineData("../a.txt")]
    [InlineData("a\0.txt")]
    public void A_name_that_leaves_the_folder_is_rejected(string name) =>
        Assert.Throws<SmbProtocolException>(() => SmbOpenFile.ReadEntries(Entry(name, isLast: true)));

    [Fact]
    public void Every_truncated_listing_is_rejected()
    {
        byte[] page = [.. Entry("a.txt", isLast: false), .. Entry("b.txt", isLast: true)];
        var lastByte = Array.FindLastIndex(page, b => b != 0);

        for (var length = 0; length <= lastByte; length++)
        {
            Assert.Throws<SmbProtocolException>(() => SmbOpenFile.ReadEntries(page.AsSpan(0, length)));
        }
    }

    private static byte[] Entry(string name, bool isLast)
    {
        var bytes = Encoding.Unicode.GetBytes(name);
        var entry = new byte[(68 + bytes.Length + 7) / 8 * 8];
        BinaryPrimitives.WriteInt32LittleEndian(entry, isLast ? 0 : entry.Length);
        BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(60), bytes.Length);
        bytes.CopyTo(entry, 68);
        return entry;
    }
}
