using System.Runtime.CompilerServices;
using DomainLogon.Files.Protocol;

namespace DomainLogon.Files.Backends;

/// <summary>Uses System.IO: for local paths, and for shares when Windows signs in with the process identity.</summary>
internal sealed class LocalBackend(KerberosContext context) : IFileBackend
{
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

    /// <summary>Copies between two local paths. System.IO can clone on file systems that support that.</summary>
    public Task CopyAsync(string source, string destination, bool overwrite, CancellationToken cancellationToken)
    {
        Task Copy() => Run(() => File.Copy(source, destination, overwrite), cancellationToken);

        // This one can take long, so an asynchronous caller gets its thread back.
        return Blocking.IsActive ? Copy() : Task.Run(Copy, cancellationToken);
    }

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
        using var names = await Run(() => (kinds switch
        {
            EntryKinds.Files => Directory.EnumerateFiles(path, pattern, options),
            EntryKinds.Directories => Directory.EnumerateDirectories(path, pattern, options),
            _ => Directory.EnumerateFileSystemEntries(path, pattern, options)
        }).GetEnumerator(), cancellationToken).ConfigureAwait(false);

        // Subfolders are opened along the way, so every step runs as the account.
        while (await Run(() => Next(names), cancellationToken).ConfigureAwait(false) is { } found)
        {
            yield return found;
        }
    }

    private static (string Path, SmbEntry Entry)? Next(IEnumerator<string> names)
    {
        while (names.MoveNext())
        {
            if (Find(names.Current) is { } entry)
            {
                return (names.Current, entry);
            }
        }

        return null;
    }

    private static SmbEntry? Find(string path)
    {
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        return info.Exists
            ? new SmbEntry(info.Name, info.Attributes, info is FileInfo file ? file.Length : 0, info.CreationTimeUtc, info.LastAccessTimeUtc, info.LastWriteTimeUtc)
            : null;
    }

    private Task Run(Action work, CancellationToken cancellationToken) => Run(() =>
    {
        work();
        return true;
    }, cancellationToken);

    private async Task<T> Run<T>(Func<T> work, CancellationToken cancellationToken)
    {
        try
        {
            return await context.RunLocallyAsync(work, cancellationToken).ConfigureAwait(false);
        }
        catch (KerberosException e)
        {
            throw new IOException($"Local files could not be opened as the domain account. {e.Message}", e);
        }
    }
}
