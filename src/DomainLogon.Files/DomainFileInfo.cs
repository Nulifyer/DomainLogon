using DomainLogon.Files.Protocol;

namespace DomainLogon.Files;

/// <summary>A file, with the members of <see cref="FileInfo"/>.</summary>
public sealed class DomainFileInfo : DomainFileSystemInfo
{
    /// <summary>Describes a file for the current <see cref="KerberosContext"/>. The file need not exist.</summary>
    /// <param name="fileName">The file.</param>
    public DomainFileInfo(string fileName)
        : this(DomainFileSystem.Current, fileName)
    {
    }

    internal DomainFileInfo(DomainFileSystem system, string path, SmbEntry? entry = null)
        : base(system, path, entry)
    {
    }

    /// <inheritdoc/>
    public override bool Exists => IsFound && !Entry.IsDirectory;

    /// <summary>The size in bytes.</summary>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    public long Length => Exists ? Entry.Length : throw new FileNotFoundException($"Could not find file '{FullName}'.", FullName);

    /// <summary>The path of the folder that holds the file.</summary>
    public string? DirectoryName => DomainPath.GetDirectoryName(FullName);

    /// <summary>The folder that holds the file.</summary>
    public DomainDirectoryInfo? Directory => DirectoryName is { } path ? new(FileSystem, path) : null;

    /// <summary>Whether the file is marked read-only.</summary>
    public bool IsReadOnly
    {
        get => Attributes.HasFlag(FileAttributes.ReadOnly);
        set => Attributes = value ? Attributes | FileAttributes.ReadOnly : Attributes & ~FileAttributes.ReadOnly;
    }

    /// <inheritdoc cref="FileInfo.Open(FileMode)"/>
    public Stream Open(FileMode mode) => FileSystem.File.Open(FullName, mode);

    /// <inheritdoc cref="FileInfo.Open(FileMode, FileAccess, FileShare)"/>
    public Stream Open(FileMode mode, FileAccess access, FileShare share = FileShare.None) => FileSystem.File.Open(FullName, mode, access, share);

    /// <inheritdoc cref="FileInfo.OpenRead"/>
    public Stream OpenRead() => FileSystem.File.OpenRead(FullName);

    /// <inheritdoc cref="FileInfo.OpenRead"/>
    public Task<Stream> OpenReadAsync(CancellationToken cancellationToken = default) => FileSystem.File.OpenReadAsync(FullName, cancellationToken);

    /// <inheritdoc cref="FileInfo.OpenWrite"/>
    public Stream OpenWrite() => FileSystem.File.OpenWrite(FullName);

    /// <inheritdoc cref="FileInfo.OpenText"/>
    public StreamReader OpenText() => FileSystem.File.OpenText(FullName);

    /// <inheritdoc cref="FileInfo.Create"/>
    public Stream Create() => FileSystem.File.Create(FullName);

    /// <summary>Copies the file and returns the copy.</summary>
    /// <param name="destFileName">The new file.</param>
    /// <param name="overwrite">Whether to replace a file that exists.</param>
    public DomainFileInfo CopyTo(string destFileName, bool overwrite = false) => Blocking.Run(() => CopyToAsync(destFileName, overwrite));

    /// <inheritdoc cref="CopyTo"/>
    /// <param name="destFileName">The new file.</param>
    /// <param name="overwrite">Whether to replace a file that exists.</param>
    /// <param name="cancellationToken">Stops the copy and removes the unfinished file.</param>
    public async Task<DomainFileInfo> CopyToAsync(string destFileName, bool overwrite = false, CancellationToken cancellationToken = default)
    {
        await FileSystem.File.CopyAsync(FullName, destFileName, overwrite, cancellationToken).ConfigureAwait(false);
        return new(FileSystem, destFileName);
    }

    /// <summary>Moves the file. This object then describes the new path.</summary>
    /// <param name="destFileName">The new path.</param>
    /// <param name="overwrite">Whether to replace a file that exists.</param>
    public void MoveTo(string destFileName, bool overwrite = false) => Blocking.Run(() => MoveToAsync(destFileName, overwrite));

    /// <inheritdoc cref="MoveTo"/>
    /// <param name="destFileName">The new path.</param>
    /// <param name="overwrite">Whether to replace a file that exists.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task MoveToAsync(string destFileName, bool overwrite = false, CancellationToken cancellationToken = default)
    {
        await FileSystem.File.MoveAsync(FullName, destFileName, overwrite, cancellationToken).ConfigureAwait(false);
        SetPath(destFileName);
    }

    /// <inheritdoc cref="FileInfo.Delete"/>
    public void Delete() => Blocking.Run(() => DeleteAsync());

    /// <inheritdoc cref="FileInfo.Delete"/>
    public async Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        await FileSystem.File.DeleteAsync(FullName, cancellationToken).ConfigureAwait(false);
        Forget();
    }
}
