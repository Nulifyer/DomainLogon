using System.Runtime.CompilerServices;
using Nulifyer.Kerberos.Smb.Files;
using Nulifyer.Kerberos.Smb.Protocol;

namespace Nulifyer.Kerberos.Smb;

/// <summary>
/// Files and folders on shares, opened with one Kerberos context. Create it once and share it, for example through dependency injection.
/// Paths that do not start with <c>\\</c> or <c>//</c> are local, so a setting can name a local folder on a developer's machine.
/// </summary>
public sealed class SmbFileSystem
{
    private static readonly ConditionalWeakTable<KerberosContext, SmbFileSystem> Shared = [];
    private readonly IFileBackend shares;

    /// <summary>Uses the given account. It does no network work.</summary>
    /// <param name="context">The account to open shares with. Disposing it closes the connections.</param>
    public SmbFileSystem(KerberosContext context)
        : this(context is null ? throw new ArgumentNullException(nameof(context))
            // For the process identity, Windows' own client also has its DFS and offline caches.
            : context.IsWindowsIdentity ? LocalBackend.Instance
            : new ShareBackend(SmbClient.For(context)))
    {
    }

    internal SmbFileSystem(IFileBackend shares)
    {
        this.shares = shares;
        File = new(this);
        Directory = new(this);
    }

    /// <summary>File operations, with the names and behavior of <see cref="System.IO.File"/>.</summary>
    public SmbFiles File { get; }

    /// <summary>Folder operations, with the names and behavior of <see cref="System.IO.Directory"/>.</summary>
    public SmbDirectories Directory { get; }

    /// <summary>The file system of the current <see cref="KerberosContext"/>.</summary>
    internal static SmbFileSystem Current => Shared.GetValue(KerberosContext.Current, static context => new(context));

    /// <summary>Describes a file, like <see cref="FileInfo"/>. The file need not exist.</summary>
    /// <param name="path">The file.</param>
    public SmbFileInfo GetFileInfo(string path) => new(this, path);

    /// <summary>Describes a folder, like <see cref="DirectoryInfo"/>. The folder need not exist.</summary>
    /// <param name="path">The folder.</param>
    public SmbDirectoryInfo GetDirectoryInfo(string path) => new(this, path);

    internal IFileBackend For(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (SmbPath.IsSharePath(path))
        {
            return shares;
        }

        // On Linux this is a legal local name, but it is nearly always a share path that lost a backslash in a settings file.
        return path[0] == '\\' && !OperatingSystem.IsWindows()
            ? throw new ArgumentException($@"'{path}' starts with one backslash. A share path starts with two, and in JSON each is written twice: ""\\\\server\\share"".", nameof(path))
            : LocalBackend.Instance;
    }
}
