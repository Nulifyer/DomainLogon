using System.Runtime.CompilerServices;
using DomainLogon.Files.Backends;

namespace DomainLogon.Files;

/// <summary>
/// Folder operations, with the names, behavior and exceptions of <see cref="Directory"/>. Get it from <see cref="DomainFileSystem.Directory"/>.
/// Links to other folders are listed but not followed.
/// </summary>
public sealed class DomainDirectories
{
    // What System.IO uses when the caller gives only a pattern.
    private static readonly EnumerationOptions Compatible = new() { MatchType = MatchType.Win32, AttributesToSkip = 0, IgnoreInaccessible = false };
    private static readonly EnumerationOptions CompatibleRecursive = new() { MatchType = MatchType.Win32, AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = true };

    private readonly DomainFileSystem system;

    internal DomainDirectories(DomainFileSystem system) => this.system = system;

    /// <summary>
    /// True when the path is a folder that this account can see. Unlike System.IO, a failed sign-in or an unreachable server is an exception,
    /// because "false" would then be a guess.
    /// </summary>
    /// <param name="path">The folder.</param>
    public bool Exists(string? path) => Blocking.Run(() => ExistsAsync(path));

    /// <inheritdoc cref="Exists"/>
    /// <param name="path">The folder.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<bool> ExistsAsync(string? path, CancellationToken cancellationToken = default) =>
        !string.IsNullOrEmpty(path) && await system.For(path).FindAsync(path, cancellationToken).ConfigureAwait(false) is { IsDirectory: true };

    /// <inheritdoc cref="Directory.CreateDirectory(string)"/>
    public DomainDirectoryInfo CreateDirectory(string path) => Blocking.Run(() => CreateDirectoryAsync(path));

    /// <inheritdoc cref="Directory.CreateDirectory(string)"/>
    public async Task<DomainDirectoryInfo> CreateDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        await system.For(path).CreateDirectoryAsync(path, cancellationToken).ConfigureAwait(false);
        return new(system, path);
    }

    /// <inheritdoc cref="Directory.Delete(string)"/>
    public void Delete(string path) => Delete(path, recursive: false);

    /// <inheritdoc cref="Directory.Delete(string, bool)"/>
    public void Delete(string path, bool recursive) => Blocking.Run(() => DeleteAsync(path, recursive));

    /// <inheritdoc cref="Directory.Delete(string, bool)"/>
    public Task DeleteAsync(string path, bool recursive = false, CancellationToken cancellationToken = default) =>
        system.For(path).DeleteDirectoryAsync(path, recursive, cancellationToken);

    /// <summary>Moves or renames a folder within its share.</summary>
    /// <param name="sourceDirName">The folder to move.</param>
    /// <param name="destDirName">The new path. It must not exist, and must be on the same share.</param>
    public void Move(string sourceDirName, string destDirName) => Blocking.Run(() => MoveAsync(sourceDirName, destDirName));

    /// <inheritdoc cref="Move"/>
    /// <param name="sourceDirName">The folder to move.</param>
    /// <param name="destDirName">The new path. It must not exist, and must be on the same share.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task MoveAsync(string sourceDirName, string destDirName, CancellationToken cancellationToken = default)
    {
        var backend = system.For(sourceDirName);
        return backend == system.For(destDirName)
            ? backend.MoveDirectoryAsync(sourceDirName, destDirName, cancellationToken)
            : throw new IOException("Source and destination path must have identical roots. Move will not work across volumes.");
    }

    // --- Listing ---

    /// <inheritdoc cref="Directory.EnumerateFiles(string)"/>
    public IEnumerable<string> EnumerateFiles(string path) => List(path, "*", Compatible, EntryKinds.Files);

    /// <inheritdoc cref="Directory.EnumerateFiles(string, string)"/>
    public IEnumerable<string> EnumerateFiles(string path, string searchPattern) => List(path, searchPattern, Compatible, EntryKinds.Files);

    /// <inheritdoc cref="Directory.EnumerateFiles(string, string, SearchOption)"/>
    public IEnumerable<string> EnumerateFiles(string path, string searchPattern, SearchOption searchOption) => List(path, searchPattern, ToOptions(searchOption), EntryKinds.Files);

    /// <inheritdoc cref="Directory.EnumerateFiles(string, string, EnumerationOptions)"/>
    public IEnumerable<string> EnumerateFiles(string path, string searchPattern, EnumerationOptions enumerationOptions) => List(path, searchPattern, enumerationOptions, EntryKinds.Files);

    /// <inheritdoc cref="Directory.EnumerateFiles(string, string)"/>
    public IAsyncEnumerable<string> EnumerateFilesAsync(string path, string searchPattern = "*", CancellationToken cancellationToken = default) => ListAsync(path, searchPattern, Compatible, EntryKinds.Files, cancellationToken);

    /// <inheritdoc cref="Directory.EnumerateFiles(string, string, SearchOption)"/>
    public IAsyncEnumerable<string> EnumerateFilesAsync(string path, string searchPattern, SearchOption searchOption, CancellationToken cancellationToken = default) => ListAsync(path, searchPattern, ToOptions(searchOption), EntryKinds.Files, cancellationToken);

    /// <inheritdoc cref="Directory.EnumerateFiles(string, string, EnumerationOptions)"/>
    public IAsyncEnumerable<string> EnumerateFilesAsync(string path, string searchPattern, EnumerationOptions enumerationOptions, CancellationToken cancellationToken = default) => ListAsync(path, searchPattern, enumerationOptions, EntryKinds.Files, cancellationToken);

    /// <inheritdoc cref="Directory.EnumerateDirectories(string)"/>
    public IEnumerable<string> EnumerateDirectories(string path) => List(path, "*", Compatible, EntryKinds.Directories);

    /// <inheritdoc cref="Directory.EnumerateDirectories(string, string)"/>
    public IEnumerable<string> EnumerateDirectories(string path, string searchPattern) => List(path, searchPattern, Compatible, EntryKinds.Directories);

    /// <inheritdoc cref="Directory.EnumerateDirectories(string, string, SearchOption)"/>
    public IEnumerable<string> EnumerateDirectories(string path, string searchPattern, SearchOption searchOption) => List(path, searchPattern, ToOptions(searchOption), EntryKinds.Directories);

    /// <inheritdoc cref="Directory.EnumerateDirectories(string, string, EnumerationOptions)"/>
    public IEnumerable<string> EnumerateDirectories(string path, string searchPattern, EnumerationOptions enumerationOptions) => List(path, searchPattern, enumerationOptions, EntryKinds.Directories);

    /// <inheritdoc cref="Directory.EnumerateDirectories(string, string)"/>
    public IAsyncEnumerable<string> EnumerateDirectoriesAsync(string path, string searchPattern = "*", CancellationToken cancellationToken = default) => ListAsync(path, searchPattern, Compatible, EntryKinds.Directories, cancellationToken);

    /// <inheritdoc cref="Directory.EnumerateDirectories(string, string, SearchOption)"/>
    public IAsyncEnumerable<string> EnumerateDirectoriesAsync(string path, string searchPattern, SearchOption searchOption, CancellationToken cancellationToken = default) => ListAsync(path, searchPattern, ToOptions(searchOption), EntryKinds.Directories, cancellationToken);

    /// <inheritdoc cref="Directory.EnumerateDirectories(string, string, EnumerationOptions)"/>
    public IAsyncEnumerable<string> EnumerateDirectoriesAsync(string path, string searchPattern, EnumerationOptions enumerationOptions, CancellationToken cancellationToken = default) => ListAsync(path, searchPattern, enumerationOptions, EntryKinds.Directories, cancellationToken);

    /// <inheritdoc cref="Directory.EnumerateFileSystemEntries(string)"/>
    public IEnumerable<string> EnumerateFileSystemEntries(string path) => List(path, "*", Compatible, EntryKinds.All);

    /// <inheritdoc cref="Directory.EnumerateFileSystemEntries(string, string)"/>
    public IEnumerable<string> EnumerateFileSystemEntries(string path, string searchPattern) => List(path, searchPattern, Compatible, EntryKinds.All);

    /// <inheritdoc cref="Directory.EnumerateFileSystemEntries(string, string, SearchOption)"/>
    public IEnumerable<string> EnumerateFileSystemEntries(string path, string searchPattern, SearchOption searchOption) => List(path, searchPattern, ToOptions(searchOption), EntryKinds.All);

    /// <inheritdoc cref="Directory.EnumerateFileSystemEntries(string, string, EnumerationOptions)"/>
    public IEnumerable<string> EnumerateFileSystemEntries(string path, string searchPattern, EnumerationOptions enumerationOptions) => List(path, searchPattern, enumerationOptions, EntryKinds.All);

    /// <inheritdoc cref="Directory.EnumerateFileSystemEntries(string, string)"/>
    public IAsyncEnumerable<string> EnumerateFileSystemEntriesAsync(string path, string searchPattern = "*", CancellationToken cancellationToken = default) => ListAsync(path, searchPattern, Compatible, EntryKinds.All, cancellationToken);

    /// <inheritdoc cref="Directory.EnumerateFileSystemEntries(string, string, SearchOption)"/>
    public IAsyncEnumerable<string> EnumerateFileSystemEntriesAsync(string path, string searchPattern, SearchOption searchOption, CancellationToken cancellationToken = default) => ListAsync(path, searchPattern, ToOptions(searchOption), EntryKinds.All, cancellationToken);

    /// <inheritdoc cref="Directory.EnumerateFileSystemEntries(string, string, EnumerationOptions)"/>
    public IAsyncEnumerable<string> EnumerateFileSystemEntriesAsync(string path, string searchPattern, EnumerationOptions enumerationOptions, CancellationToken cancellationToken = default) => ListAsync(path, searchPattern, enumerationOptions, EntryKinds.All, cancellationToken);

    /// <inheritdoc cref="Directory.GetFiles(string)"/>
    public string[] GetFiles(string path) => [.. EnumerateFiles(path)];

    /// <inheritdoc cref="Directory.GetFiles(string, string)"/>
    public string[] GetFiles(string path, string searchPattern) => [.. EnumerateFiles(path, searchPattern)];

    /// <inheritdoc cref="Directory.GetFiles(string, string, SearchOption)"/>
    public string[] GetFiles(string path, string searchPattern, SearchOption searchOption) => [.. EnumerateFiles(path, searchPattern, searchOption)];

    /// <inheritdoc cref="Directory.GetFiles(string, string, EnumerationOptions)"/>
    public string[] GetFiles(string path, string searchPattern, EnumerationOptions enumerationOptions) => [.. EnumerateFiles(path, searchPattern, enumerationOptions)];

    /// <inheritdoc cref="Directory.GetDirectories(string)"/>
    public string[] GetDirectories(string path) => [.. EnumerateDirectories(path)];

    /// <inheritdoc cref="Directory.GetDirectories(string, string)"/>
    public string[] GetDirectories(string path, string searchPattern) => [.. EnumerateDirectories(path, searchPattern)];

    /// <inheritdoc cref="Directory.GetDirectories(string, string, SearchOption)"/>
    public string[] GetDirectories(string path, string searchPattern, SearchOption searchOption) => [.. EnumerateDirectories(path, searchPattern, searchOption)];

    /// <inheritdoc cref="Directory.GetDirectories(string, string, EnumerationOptions)"/>
    public string[] GetDirectories(string path, string searchPattern, EnumerationOptions enumerationOptions) => [.. EnumerateDirectories(path, searchPattern, enumerationOptions)];

    /// <inheritdoc cref="Directory.GetFileSystemEntries(string)"/>
    public string[] GetFileSystemEntries(string path) => [.. EnumerateFileSystemEntries(path)];

    /// <inheritdoc cref="Directory.GetFileSystemEntries(string, string)"/>
    public string[] GetFileSystemEntries(string path, string searchPattern) => [.. EnumerateFileSystemEntries(path, searchPattern)];

    /// <inheritdoc cref="Directory.GetFileSystemEntries(string, string, SearchOption)"/>
    public string[] GetFileSystemEntries(string path, string searchPattern, SearchOption searchOption) => [.. EnumerateFileSystemEntries(path, searchPattern, searchOption)];

    /// <inheritdoc cref="Directory.GetFileSystemEntries(string, string, EnumerationOptions)"/>
    public string[] GetFileSystemEntries(string path, string searchPattern, EnumerationOptions enumerationOptions) => [.. EnumerateFileSystemEntries(path, searchPattern, enumerationOptions)];

    internal static EnumerationOptions ToOptions(SearchOption option) => option switch
    {
        SearchOption.TopDirectoryOnly => Compatible,
        SearchOption.AllDirectories => CompatibleRecursive,
        _ => throw new ArgumentOutOfRangeException(nameof(option))
    };

    /// <summary>Turns an asynchronous listing into a synchronous one. The first page is read at once, so that a missing folder is reported by the call.</summary>
    internal static IEnumerable<T> ToEnumerable<T>(IAsyncEnumerable<T> source)
    {
        var enumerator = source.GetAsyncEnumerator();
        bool hasFirst;
        try
        {
            hasFirst = Blocking.Run(() => enumerator.MoveNextAsync().AsTask());
        }
        catch
        {
            Blocking.Run(() => enumerator.DisposeAsync().AsTask());
            throw;
        }

        return new OneTimeListing<T>(enumerator, hasFirst, source);
    }

    private IEnumerable<string> List(string path, string pattern, EnumerationOptions options, EntryKinds kinds) =>
        ToEnumerable(ListAsync(path, pattern, options, kinds, CancellationToken.None));

    private IAsyncEnumerable<string> ListAsync(string path, string pattern, EnumerationOptions options, EntryKinds kinds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(options);
        return SelectPaths(system.For(path).EnumerateAsync(path, pattern, options, kinds, cancellationToken), cancellationToken);

        static async IAsyncEnumerable<string> SelectPaths(IAsyncEnumerable<(string Path, Protocol.SmbEntry Entry)> entries, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var (path, _) in entries.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                yield return path;
            }
        }
    }
}
