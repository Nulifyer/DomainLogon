using Nulifyer.Kerberos.Smb.Protocol;

namespace Nulifyer.Kerberos.Smb.Files;

[Flags]
internal enum EntryKinds
{
    Files = 1,
    Directories = 2,
    All = Files | Directories
}

/// <summary>The few operations that everything else is built from, once for shares and once for System.IO.</summary>
internal interface IFileBackend
{
    Task<Stream> OpenAsync(string path, FileStreamOptions options, CancellationToken cancellationToken);

    /// <summary>Returns null when nothing has this path, and also when it cannot be seen, as System.IO's Exists does.</summary>
    Task<SmbEntry?> FindAsync(string path, CancellationToken cancellationToken);

    /// <summary>Changes the attributes and times that are not null.</summary>
    Task SetAsync(string path, FileAttributes? attributes, DateTimeOffset? createdAt, DateTimeOffset? accessedAt, DateTimeOffset? writtenAt, CancellationToken cancellationToken);

    Task DeleteFileAsync(string path, CancellationToken cancellationToken);

    Task DeleteDirectoryAsync(string path, bool recursive, CancellationToken cancellationToken);

    Task CreateDirectoryAsync(string path, CancellationToken cancellationToken);

    /// <summary>Returns false when the two paths are not on the same share, so that only copying can move the file.</summary>
    Task<bool> TryMoveFileAsync(string source, string destination, bool overwrite, CancellationToken cancellationToken);

    Task MoveDirectoryAsync(string source, string destination, CancellationToken cancellationToken);

    /// <summary>Lists entries with their full path, which starts with <paramref name="path"/> as given.</summary>
    IAsyncEnumerable<(string Path, SmbEntry Entry)> EnumerateAsync(string path, string pattern, EnumerationOptions options, EntryKinds kinds, CancellationToken cancellationToken);
}
