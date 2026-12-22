namespace Nulifyer.Kerberos.Smb.Protocol;

/// <summary>A path on a share, split into its parts. The path uses backslashes and has none at either end.</summary>
internal readonly record struct SmbLocation(string Server, string Share, string Path)
{
    public override string ToString() => Path.Length == 0 ? $@"\\{Server}\{Share}" : $@"\\{Server}\{Share}\{Path}";
}
