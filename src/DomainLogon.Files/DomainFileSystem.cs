using System.Runtime.CompilerServices;
using DomainLogon.Files.Backends;
using DomainLogon.Files.Protocol;

namespace DomainLogon.Files;

/// <summary>
/// Files and folders on shares, opened with one Kerberos context. Create it once and share it, for example through dependency injection.
/// Paths that do not start with <c>\\</c> or <c>//</c> are local, so a setting can name a local folder on a developer's machine.
/// On Windows, local paths are also opened as the account of the context, unless <see cref="KerberosOptions.LocalFilesAsProcess"/> is set.
/// </summary>
public sealed class DomainFileSystem
{
    private static readonly ConditionalWeakTable<KerberosContext, DomainFileSystem> Shared = [];
    private readonly IFileBackend shares;
    private readonly LocalBackend local;

    /// <summary>Uses the given account. It does no network work.</summary>
    /// <param name="context">The account to open shares with. Disposing it closes the connections.</param>
    public DomainFileSystem(KerberosContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        local = new(context);
        // For the process identity, Windows' own client also has its DFS and offline caches.
        shares = context.IsWindowsIdentity ? local : new ShareBackend(SmbClient.For(context));
        File = new(this);
        Directory = new(this);
    }

    /// <summary>File operations, with the names and behavior of <see cref="System.IO.File"/>.</summary>
    public DomainFiles File { get; }

    /// <summary>Folder operations, with the names and behavior of <see cref="System.IO.Directory"/>.</summary>
    public DomainDirectories Directory { get; }

    /// <summary>The file system of the current <see cref="KerberosContext"/>.</summary>
    internal static DomainFileSystem Current => Shared.GetValue(KerberosContext.Current, static context => new(context));

    /// <summary>Describes a file, like <see cref="FileInfo"/>. The file need not exist.</summary>
    /// <param name="path">The file.</param>
    public DomainFileInfo GetFileInfo(string path) => new(this, path);

    /// <summary>Describes a folder, like <see cref="DirectoryInfo"/>. The folder need not exist.</summary>
    /// <param name="path">The folder.</param>
    public DomainDirectoryInfo GetDirectoryInfo(string path) => new(this, path);

    internal IFileBackend For(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (DomainPath.IsSharePath(path))
        {
            return shares;
        }

        // On Linux this is a legal local name, but it is nearly always a share path that lost a backslash in a settings file.
        return path[0] == '\\' && !OperatingSystem.IsWindows()
            ? throw new ArgumentException($@"'{path}' starts with one backslash. A share path starts with two, and in JSON each is written twice: ""\\\\server\\share"".", nameof(path))
            : local;
    }
}
