using System.Runtime.CompilerServices;
using Nulifyer.Kerberos.Smb.Protocol;

namespace Nulifyer.Kerberos.Smb.Files;

/// <summary>Uses System.IO: for local paths, and for shares when Windows signs in with the process identity.</summary>
internal sealed class LocalBackend : IFileBackend
{
    public static LocalBackend Instance { get; } = new();

    public Task<Stream> OpenAsync(string path, FileStreamOptions options, CancellationToken cancellationToken) =>
        Run<Stream>(() => new FileStream(path, options), cancellationToken);

    public Task<SmbEntry?> FindAsync(string path, CancellationToken cancellationToken) => Run(() => Find(path), cancellationToken);

    public Task SetAsync(string path, FileAttributes? attributes, DateTimeOffset? createdAt, DateTimeOffset? accessedAt, DateTimeOffset? writtenAt, CancellationToken cancellationToken) =>
        Run(() =>
        {
            if (attributes is { } value)
            {
                File.SetAttributes(path, value);
            }

            if (createdAt is { } created)
            {
                File.SetCreationTimeUtc(path, created.UtcDateTime);
            }

            if (accessedAt is { } accessed)
            {
                File.SetLastAccessTimeUtc(path, accessed.UtcDateTime);
            }

            if (writtenAt is { } written)
            {
                File.SetLastWriteTimeUtc(path, written.UtcDateTime);
            }

            return true;
        }, cancellationToken);

    public Task DeleteFileAsync(string path, CancellationToken cancellationToken) => Run(() => File.Delete(path), cancellationToken);

    public Task DeleteDirectoryAsync(string path, bool recursive, CancellationToken cancellationToken) => Run(() => Directory.Delete(path, recursive), cancellationToken);

    public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken) => Run(() => _ = Directory.CreateDirectory(path), cancellationToken);

    // System.IO copies by itself when the paths are on different volumes.
    public Task<bool> TryMoveFileAsync(string source, string destination, bool overwrite, CancellationToken cancellationToken) =>
        Run(() =>
        {
            File.Move(source, destination, overwrite);
            return true;
        }, cancellationToken);

    public Task MoveDirectoryAsync(string source, string destination, CancellationToken cancellationToken) => Run(() => Directory.Move(source, destination), cancellationToken);

    public async IAsyncEnumerable<(string Path, SmbEntry Entry)> EnumerateAsync(string path, string pattern, EnumerationOptions options, EntryKinds kinds, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        var names = kinds switch
        {
            EntryKinds.Files => Directory.EnumerateFiles(path, pattern, options),
            EntryKinds.Directories => Directory.EnumerateDirectories(path, pattern, options),
            _ => Directory.EnumerateFileSystemEntries(path, pattern, options)
        };
        foreach (var name in names)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Find(name) is { } entry)
            {
                yield return (name, entry);
            }
        }
    }

    private static SmbEntry? Find(string path)
    {
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        return info.Exists
            ? new SmbEntry(info.Name, info.Attributes, info is FileInfo file ? file.Length : 0, info.CreationTimeUtc, info.LastAccessTimeUtc, info.LastWriteTimeUtc)
            : null;
    }

    private static Task Run(Action work, CancellationToken cancellationToken) => Run(() =>
    {
        work();
        return true;
    }, cancellationToken);

    /// <summary>Puts exceptions in the task, as asynchronous callers expect.</summary>
    private static Task<T> Run<T>(Func<T> work, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(cancellationToken);
        }

        try
        {
            return Task.FromResult(work());
        }
        catch (Exception e)
        {
            return Task.FromException<T>(e);
        }
    }
}
