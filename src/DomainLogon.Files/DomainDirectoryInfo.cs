using System.Runtime.CompilerServices;
using DomainLogon.Files.Backends;
using DomainLogon.Files.Protocol;

namespace DomainLogon.Files;

/// <summary>
/// A folder, with the members of <see cref="DirectoryInfo"/>. Its listings return items that already have their size and times,
/// so choosing files by age or size needs no further request.
/// </summary>
public sealed class DomainDirectoryInfo : DomainFileSystemInfo
{
    /// <summary>Describes a folder for the current <see cref="KerberosContext"/>. The folder need not exist.</summary>
    /// <param name="path">The folder.</param>
    public DomainDirectoryInfo(string path)
        : this(DomainFileSystem.Current, path)
    {
    }

    internal DomainDirectoryInfo(DomainFileSystem system, string path, SmbEntry? entry = null)
        : base(system, path, entry)
    {
    }

    /// <inheritdoc/>
    public override bool Exists => IsFound && Entry.IsDirectory;

    /// <summary>The folder that holds this one, or null for the share itself.</summary>
    public DomainDirectoryInfo? Parent => DomainPath.GetDirectoryName(FullName) is { } path ? new(FileSystem, path) : null;

    /// <inheritdoc cref="DirectoryInfo.Create"/>
    public void Create()
    {
        FileSystem.Directory.CreateDirectory(FullName);
        Forget();
    }

    /// <inheritdoc cref="DirectoryInfo.CreateSubdirectory(string)"/>
    public DomainDirectoryInfo CreateSubdirectory(string path) => FileSystem.Directory.CreateDirectory(DomainPath.Combine(FullName, path));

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
    public IEnumerable<DomainFileInfo> EnumerateFiles(string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
        DomainDirectories.ToEnumerable(EnumerateFilesAsync(searchPattern, searchOption));

    /// <inheritdoc cref="DirectoryInfo.EnumerateFiles(string, SearchOption)"/>
    public IAsyncEnumerable<DomainFileInfo> EnumerateFilesAsync(string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly, CancellationToken cancellationToken = default) =>
        ListAsync(searchPattern, searchOption, EntryKinds.Files, (path, entry) => new DomainFileInfo(FileSystem, path, entry), cancellationToken);

    /// <inheritdoc cref="DirectoryInfo.GetFiles(string, SearchOption)"/>
    public DomainFileInfo[] GetFiles(string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) => [.. EnumerateFiles(searchPattern, searchOption)];

    /// <inheritdoc cref="DirectoryInfo.EnumerateDirectories(string, SearchOption)"/>
    public IEnumerable<DomainDirectoryInfo> EnumerateDirectories(string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
        DomainDirectories.ToEnumerable(EnumerateDirectoriesAsync(searchPattern, searchOption));

    /// <inheritdoc cref="DirectoryInfo.EnumerateDirectories(string, SearchOption)"/>
    public IAsyncEnumerable<DomainDirectoryInfo> EnumerateDirectoriesAsync(string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly, CancellationToken cancellationToken = default) =>
        ListAsync(searchPattern, searchOption, EntryKinds.Directories, (path, entry) => new DomainDirectoryInfo(FileSystem, path, entry), cancellationToken);

    /// <inheritdoc cref="DirectoryInfo.GetDirectories(string, SearchOption)"/>
    public DomainDirectoryInfo[] GetDirectories(string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) => [.. EnumerateDirectories(searchPattern, searchOption)];

    private async IAsyncEnumerable<T> ListAsync<T>(string pattern, SearchOption option, EntryKinds kinds, Func<string, SmbEntry, T> create, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var (path, entry) in FileSystem.For(FullName).EnumerateAsync(FullName, pattern, DomainDirectories.ToOptions(option), kinds, cancellationToken).ConfigureAwait(false))
        {
            yield return create(path, entry);
        }
    }
}
