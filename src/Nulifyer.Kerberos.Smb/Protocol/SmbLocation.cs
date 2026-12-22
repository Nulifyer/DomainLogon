namespace Nulifyer.Kerberos.Smb.Protocol;

/// <summary>A path on a share, split into its parts. The path uses backslashes and has none at either end.</summary>
internal readonly record struct SmbLocation(string Server, string Share, string Path)
{
    /// <summary>The path with one leading backslash, which is how DFS writes it.</summary>
    public string DfsPath => ToString()[1..];

    /// <summary>Reads the form that <see cref="DfsPath"/> writes.</summary>
    public static SmbLocation FromDfsPath(string path)
    {
        var parts = path.TrimStart('\\').Split('\\', 3);
        return parts.Length >= 2 && parts[0].Length > 0 && parts[1].Length > 0
            ? new(parts[0], parts[1], parts.Length == 3 ? parts[2] : "")
            : throw new SmbProtocolException($"The server's DFS referral names an invalid target: '{path}'.");
    }

    public SmbLocation Append(string name) => this with { Path = Path.Length == 0 ? name : $@"{Path}\{name}" };

    public bool IsSameShare(SmbLocation other) =>
        string.Equals(Server, other.Server, StringComparison.OrdinalIgnoreCase) && string.Equals(Share, other.Share, StringComparison.OrdinalIgnoreCase);

    public override string ToString() => Path.Length == 0 ? $@"\\{Server}\{Share}" : $@"\\{Server}\{Share}\{Path}";
}
