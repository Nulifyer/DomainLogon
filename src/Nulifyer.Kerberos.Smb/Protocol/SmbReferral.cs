using System.Buffers.Binary;
using System.Text;

namespace Nulifyer.Kerberos.Smb.Protocol;

/// <summary>A server's answer to "where is this DFS path really?" (MS-DFSC). It holds for everything below <see cref="Prefix"/>.</summary>
internal sealed record SmbReferral(string Prefix, IReadOnlyList<string> Targets, DateTimeOffset ExpiresAt)
{
    public const uint GetReferrals = 0x00060194;
    public const int MaxResponse = 56 * 1024;

    public static byte[] BuildRequest(string path) => [4, 0, .. Encoding.Unicode.GetBytes(path), 0, 0];

    /// <param name="path">The path that was asked for, as <c>\server\share\folder</c>.</param>
    /// <param name="data">The server's answer.</param>
    public static SmbReferral Parse(string path, ReadOnlySpan<byte> data)
    {
        try
        {
            // The part of the path that the answer covers, in bytes. The rest is appended to the target.
            var consumed = Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(data) / 2, path.Length);
            var count = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
            var targets = new List<string>();
            var seconds = 0u;
            var entry = data[8..];
            for (var i = 0; i < count; i++)
            {
                var version = BinaryPrimitives.ReadUInt16LittleEndian(entry);
                var size = BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]);
                var flags = BinaryPrimitives.ReadUInt16LittleEndian(entry[6..]);
                // Entries of version 1 have no lifetime, and name lists describe domains instead of targets. Neither is asked for.
                var isNameList = version >= 3 && (flags & 2) != 0;
                if (version is >= 2 and <= 4 && !isNameList)
                {
                    seconds = BinaryPrimitives.ReadUInt32LittleEndian(entry[(version == 2 ? 12 : 8)..]);
                    var address = BinaryPrimitives.ReadUInt16LittleEndian(entry[(version == 2 ? 20 : 16)..]);
                    targets.Add(ReadText(entry[address..]).TrimEnd('\\'));
                }

                if (size == 0)
                {
                    break;
                }

                entry = entry[size..];
            }

            // A short lifetime would ask the server again for nearly every file.
            return new(path[..consumed].TrimEnd('\\'), targets, DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(seconds, 30, 3600)));
        }
        catch (ArgumentOutOfRangeException e)
        {
            throw new SmbProtocolException("The server's DFS referral is malformed.", e);
        }
    }

    /// <summary>True when the path is the prefix or lies below it.</summary>
    public bool Covers(string path) =>
        path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && (path.Length == Prefix.Length || path[Prefix.Length] == '\\');

    private static string ReadText(ReadOnlySpan<byte> data)
    {
        var length = 0;
        while (BinaryPrimitives.ReadUInt16LittleEndian(data[length..]) != 0)
        {
            length += 2;
        }

        return Encoding.Unicode.GetString(data[..length]);
    }
}
