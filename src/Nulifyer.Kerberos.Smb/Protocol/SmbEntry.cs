using System.Buffers.Binary;

namespace Nulifyer.Kerberos.Smb.Protocol;

/// <summary>What the server says about one file or directory.</summary>
internal readonly record struct SmbEntry(string Name, FileAttributes Attributes, long Length, DateTimeOffset CreatedAt, DateTimeOffset AccessedAt, DateTimeOffset WrittenAt)
{
    /// <summary>True for a link to another share. Only listings tell, because opening one opens its target.</summary>
    public bool IsDfsLink { get; init; }

    public bool IsDirectory => Attributes.HasFlag(FileAttributes.Directory);

    /// <summary>Reads three consecutive timestamps: creation, last access and last write.</summary>
    public static SmbEntry Read(string name, ReadOnlySpan<byte> times, uint attributes, long length) => new(
        name,
        attributes == 0 ? FileAttributes.Normal : (FileAttributes)attributes,
        length,
        ReadTime(times),
        ReadTime(times[8..]),
        ReadTime(times[16..]));

    public static long ToFileTime(DateTimeOffset? time) => time?.ToFileTime() ?? 0;

    private static DateTimeOffset ReadTime(ReadOnlySpan<byte> field)
    {
        var value = BinaryPrimitives.ReadInt64LittleEndian(field);
        return value >= 0 && value <= DateTimeOffset.MaxValue.ToFileTime() ? DateTimeOffset.FromFileTime(value) : DateTimeOffset.FromFileTime(0);
    }
}
