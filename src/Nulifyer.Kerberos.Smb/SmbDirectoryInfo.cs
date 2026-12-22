using System.Runtime.CompilerServices;
using Nulifyer.Kerberos.Smb.Files;
using Nulifyer.Kerberos.Smb.Protocol;

namespace Nulifyer.Kerberos.Smb;

/// <summary>
/// A folder, with the members of <see cref="DirectoryInfo"/>. Its listings return items that already have their size and times,
/// so choosing files by age or size needs no further request.
/// </summary>
public sealed class SmbDirectoryInfo : SmbFileSystemInfo
{
    /// <summary>Describes a folder for the current <see cref="KerberosContext"/>. The folder need not exist.</summary>
    /// <param name="path">The folder.</param>
    public SmbDirectoryInfo(string path)
        : this(SmbFileSystem.Current, path)
    {
    }

    internal SmbDirectoryInfo(SmbFileSystem system, string path, SmbEntry? entry = null)
        : base(system, path, entry)
    {
    }

    /// <inheritdoc/>
    public override bool Exists => IsFound && Entry.IsDirectory;

    /// <summary>The folder that holds this one, or null for the share itself.</summary>
    public SmbDirectoryInfo? Parent => SmbPath.GetDirectoryName(FullName) is { } path ? new(FileSystem, path) : null;

    /// <inheritdoc cref="DirectoryInfo.Create"/>
    public void Create()
    {
        FileSystem.Directory.CreateDirectory(FullName);
        Forget();
    }

    /// <inheritdoc cref="DirectoryInfo.CreateSubdirectory(string)"/>
    public SmbDirectoryInfo CreateSubdirectory(string path) => FileSystem.Directory.CreateDirectory(SmbPath.Combine(FullName, path));

    /// <inheritdoc cref="DirectoryInfo.Delete(bool)"/>
    public void Delete(bool recursive = false)
    {
        FileSystem.Directory.Delete(FullName, recursive);
        Forget();
    }

    /// <summary>Moves the folder within its share. This object then describes the new path.</summary>
    /// <param name="destDirName">The new path.</param>
    public void MoveTo(string destDirName)
    {
        FileSystem.Directory.Move(FullName, destDirName);
        SetPath(destDirName);
    }

    /// <inheritdoc cref="DirectoryInfo.EnumerateFiles(string, SearchOption)"/>
    public IEnumerable<SmbFileInfo> EnumerateFiles(string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
        SmbDirectories.ToEnumerable(EnumerateFilesAsync(searchPattern, searchOption));

    /// <inheritdoc cref="DirectoryInfo.EnumerateFiles(string, SearchOption)"/>
    public IAsyncEnumerable<SmbFileInfo> EnumerateFilesAsync(string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly, CancellationToken cancellationToken = default) =>
        ListAsync(searchPattern, searchOption, EntryKinds.Files, (path, entry) => new SmbFileInfo(FileSystem, path, entry), cancellationToken);

    /// <inheritdoc cref="DirectoryInfo.GetFiles(string, SearchOption)"/>
    public SmbFileInfo[] GetFiles(string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) => [.. EnumerateFiles(searchPattern, searchOption)];

    /// <inheritdoc cref="DirectoryInfo.EnumerateDirectories(string, SearchOption)"/>
    public IEnumerable<SmbDirectoryInfo> EnumerateDirectories(string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
        SmbDirectories.ToEnumerable(EnumerateDirectoriesAsync(searchPattern, searchOption));

    /// <inheritdoc cref="DirectoryInfo.EnumerateDirectories(string, SearchOption)"/>
    public IAsyncEnumerable<SmbDirectoryInfo> EnumerateDirectoriesAsync(string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly, CancellationToken cancellationToken = default) =>
        ListAsync(searchPattern, searchOption, EntryKinds.Directories, (path, entry) => new SmbDirectoryInfo(FileSystem, path, entry), cancellationToken);

    /// <inheritdoc cref="DirectoryInfo.GetDirectories(string, SearchOption)"/>
    public SmbDirectoryInfo[] GetDirectories(string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) => [.. EnumerateDirectories(searchPattern, searchOption)];

    private async IAsyncEnumerable<T> ListAsync<T>(string pattern, SearchOption option, EntryKinds kinds, Func<string, SmbEntry, T> create, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var (path, entry) in FileSystem.For(FullName).EnumerateAsync(FullName, pattern, SmbDirectories.ToOptions(option), kinds, cancellationToken).ConfigureAwait(false))
        {
            yield return create(path, entry);
        }
    }
}
