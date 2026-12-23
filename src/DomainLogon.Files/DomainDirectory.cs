namespace DomainLogon.Files;

/// <summary>
/// Folder operations for the current <see cref="KerberosContext"/>, with the names, behavior and exceptions of <see cref="Directory"/>.
/// Use them inside a <c>using (kerberos.Use())</c> block. Outside one, they use the identity of the process.
/// </summary>
public static class DomainDirectory
{
    /// <summary>
    /// True when the path is a folder that this account can see. Unlike System.IO, a failed sign-in or an unreachable server is an exception,
    /// because "false" would then be a guess.
    /// </summary>
    /// <param name="path">The folder.</param>
    public static bool Exists(string? path) => DomainFileSystem.Current.Directory.Exists(path);

    /// <inheritdoc cref="Exists"/>
    /// <param name="path">The folder.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public static Task<bool> ExistsAsync(string? path, CancellationToken cancellationToken = default) => DomainFileSystem.Current.Directory.ExistsAsync(path, cancellationToken);

    /// <inheritdoc cref="Directory.CreateDirectory(string)"/>
    public static DomainDirectoryInfo CreateDirectory(string path) => DomainFileSystem.Current.Directory.CreateDirectory(path);

    /// <inheritdoc cref="Directory.CreateDirectory(string)"/>
    public static Task<DomainDirectoryInfo> CreateDirectoryAsync(string path, CancellationToken cancellationToken = default) => DomainFileSystem.Current.Directory.CreateDirectoryAsync(path, cancellationToken);

    /// <inheritdoc cref="Directory.Delete(string)"/>
    public static void Delete(string path) => DomainFileSystem.Current.Directory.Delete(path);

    /// <inheritdoc cref="Directory.Delete(string, bool)"/>
    public static void Delete(string path, bool recursive) => DomainFileSystem.Current.Directory.Delete(path, recursive);

    /// <inheritdoc cref="Directory.Delete(string, bool)"/>
    public static Task DeleteAsync(string path, bool recursive = false, CancellationToken cancellationToken = default) => DomainFileSystem.Current.Directory.DeleteAsync(path, recursive, cancellationToken);

    /// <summary>Moves or renames a folder within its share.</summary>
    /// <param name="sourceDirName">The folder to move.</param>
    /// <param name="destDirName">The new path. It must not exist, and must be on the same share.</param>
    public static void Move(string sourceDirName, string destDirName) => DomainFileSystem.Current.Directory.Move(sourceDirName, destDirName);

    /// <inheritdoc cref="Move"/>
    /// <param name="sourceDirName">The folder to move.</param>
    /// <param name="destDirName">The new path. It must not exist, and must be on the same share.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public static Task MoveAsync(string sourceDirName, string destDirName, CancellationToken cancellationToken = default) => DomainFileSystem.Current.Directory.MoveAsync(sourceDirName, destDirName, cancellationToken);

    // --- Listing ---

    /// <inheritdoc cref="Directory.EnumerateFiles(string)"/>
    public static IEnumerable<string> EnumerateFiles(string path) => DomainFileSystem.Current.Directory.EnumerateFiles(path);

    /// <inheritdoc cref="Directory.EnumerateFiles(string, string)"/>
    public static IEnumerable<string> EnumerateFiles(string path, string searchPattern) => DomainFileSystem.Current.Directory.EnumerateFiles(path, searchPattern);

    /// <inheritdoc cref="Directory.EnumerateFiles(string, string, SearchOption)"/>
    public static IEnumerable<string> EnumerateFiles(string path, string searchPattern, SearchOption searchOption) => DomainFileSystem.Current.Directory.EnumerateFiles(path, searchPattern, searchOption);

    /// <inheritdoc cref="Directory.EnumerateFiles(string, string, EnumerationOptions)"/>
    public static IEnumerable<string> EnumerateFiles(string path, string searchPattern, EnumerationOptions enumerationOptions) => DomainFileSystem.Current.Directory.EnumerateFiles(path, searchPattern, enumerationOptions);

    /// <inheritdoc cref="Directory.EnumerateFiles(string, string)"/>
    public static IAsyncEnumerable<string> EnumerateFilesAsync(string path, string searchPattern = "*", CancellationToken cancellationToken = default) => DomainFileSystem.Current.Directory.EnumerateFilesAsync(path, searchPattern, cancellationToken);

    /// <inheritdoc cref="Directory.EnumerateFiles(string, string, SearchOption)"/>
    public static IAsyncEnumerable<string> EnumerateFilesAsync(string path, string searchPattern, SearchOption searchOption, CancellationToken cancellationToken = default) => DomainFileSystem.Current.Directory.EnumerateFilesAsync(path, searchPattern, searchOption, cancellationToken);

    /// <inheritdoc cref="Directory.EnumerateFiles(string, string, EnumerationOptions)"/>
    public static IAsyncEnumerable<string> EnumerateFilesAsync(string path, string searchPattern, EnumerationOptions enumerationOptions, CancellationToken cancellationToken = default) => DomainFileSystem.Current.Directory.EnumerateFilesAsync(path, searchPattern, enumerationOptions, cancellationToken);

    /// <inheritdoc cref="Directory.EnumerateDirectories(string)"/>
    public static IEnumerable<string> EnumerateDirectories(string path) => DomainFileSystem.Current.Directory.EnumerateDirectories(path);

    /// <inheritdoc cref="Directory.EnumerateDirectories(string, string)"/>
    public static IEnumerable<string> EnumerateDirectories(string path, string searchPattern) => DomainFileSystem.Current.Directory.EnumerateDirectories(path, searchPattern);

    /// <inheritdoc cref="Directory.EnumerateDirectories(string, string, SearchOption)"/>
    public static IEnumerable<string> EnumerateDirectories(string path, string searchPattern, SearchOption searchOption) => DomainFileSystem.Current.Directory.EnumerateDirectories(path, searchPattern, searchOption);

    /// <inheritdoc cref="Directory.EnumerateDirectories(string, string, EnumerationOptions)"/>
    public static IEnumerable<string> EnumerateDirectories(string path, string searchPattern, EnumerationOptions enumerationOptions) => DomainFileSystem.Current.Directory.EnumerateDirectories(path, searchPattern, enumerationOptions);

    /// <inheritdoc cref="Directory.EnumerateDirectories(string, string)"/>
    public static IAsyncEnumerable<string> EnumerateDirectoriesAsync(string path, string searchPattern = "*", CancellationToken cancellationToken = default) => DomainFileSystem.Current.Directory.EnumerateDirectoriesAsync(path, searchPattern, cancellationToken);

    /// <inheritdoc cref="Directory.EnumerateDirectories(string, string, SearchOption)"/>
    public static IAsyncEnumerable<string> EnumerateDirectoriesAsync(string path, string searchPattern, SearchOption searchOption, CancellationToken cancellationToken = default) => DomainFileSystem.Current.Directory.EnumerateDirectoriesAsync(path, searchPattern, searchOption, cancellationToken);

    /// <inheritdoc cref="Directory.EnumerateDirectories(string, string, EnumerationOptions)"/>
    public static IAsyncEnumerable<string> EnumerateDirectoriesAsync(string path, string searchPattern, EnumerationOptions enumerationOptions, CancellationToken cancellationToken = default) => DomainFileSystem.Current.Directory.EnumerateDirectoriesAsync(path, searchPattern, enumerationOptions, cancellationToken);

    /// <inheritdoc cref="Directory.EnumerateFileSystemEntries(string)"/>
    public static IEnumerable<string> EnumerateFileSystemEntries(string path) => DomainFileSystem.Current.Directory.EnumerateFileSystemEntries(path);

    /// <inheritdoc cref="Directory.EnumerateFileSystemEntries(string, string)"/>
    public static IEnumerable<string> EnumerateFileSystemEntries(string path, string searchPattern) => DomainFileSystem.Current.Directory.EnumerateFileSystemEntries(path, searchPattern);

    /// <inheritdoc cref="Directory.EnumerateFileSystemEntries(string, string, SearchOption)"/>
    public static IEnumerable<string> EnumerateFileSystemEntries(string path, string searchPattern, SearchOption searchOption) => DomainFileSystem.Current.Directory.EnumerateFileSystemEntries(path, searchPattern, searchOption);

    /// <inheritdoc cref="Directory.EnumerateFileSystemEntries(string, string, EnumerationOptions)"/>
    public static IEnumerable<string> EnumerateFileSystemEntries(string path, string searchPattern, EnumerationOptions enumerationOptions) => DomainFileSystem.Current.Directory.EnumerateFileSystemEntries(path, searchPattern, enumerationOptions);

    /// <inheritdoc cref="Directory.EnumerateFileSystemEntries(string, string)"/>
    public static IAsyncEnumerable<string> EnumerateFileSystemEntriesAsync(string path, string searchPattern = "*", CancellationToken cancellationToken = default) => DomainFileSystem.Current.Directory.EnumerateFileSystemEntriesAsync(path, searchPattern, cancellationToken);

    /// <inheritdoc cref="Directory.EnumerateFileSystemEntries(string, string, SearchOption)"/>
    public static IAsyncEnumerable<string> EnumerateFileSystemEntriesAsync(string path, string searchPattern, SearchOption searchOption, CancellationToken cancellationToken = default) => DomainFileSystem.Current.Directory.EnumerateFileSystemEntriesAsync(path, searchPattern, searchOption, cancellationToken);

    /// <inheritdoc cref="Directory.EnumerateFileSystemEntries(string, string, EnumerationOptions)"/>
    public static IAsyncEnumerable<string> EnumerateFileSystemEntriesAsync(string path, string searchPattern, EnumerationOptions enumerationOptions, CancellationToken cancellationToken = default) => DomainFileSystem.Current.Directory.EnumerateFileSystemEntriesAsync(path, searchPattern, enumerationOptions, cancellationToken);

    /// <inheritdoc cref="Directory.GetFiles(string)"/>
    public static string[] GetFiles(string path) => DomainFileSystem.Current.Directory.GetFiles(path);

    /// <inheritdoc cref="Directory.GetFiles(string, string)"/>
    public static string[] GetFiles(string path, string searchPattern) => DomainFileSystem.Current.Directory.GetFiles(path, searchPattern);

    /// <inheritdoc cref="Directory.GetFiles(string, string, SearchOption)"/>
    public static string[] GetFiles(string path, string searchPattern, SearchOption searchOption) => DomainFileSystem.Current.Directory.GetFiles(path, searchPattern, searchOption);

    /// <inheritdoc cref="Directory.GetFiles(string, string, EnumerationOptions)"/>
    public static string[] GetFiles(string path, string searchPattern, EnumerationOptions enumerationOptions) => DomainFileSystem.Current.Directory.GetFiles(path, searchPattern, enumerationOptions);

    /// <inheritdoc cref="Directory.GetDirectories(string)"/>
    public static string[] GetDirectories(string path) => DomainFileSystem.Current.Directory.GetDirectories(path);

    /// <inheritdoc cref="Directory.GetDirectories(string, string)"/>
    public static string[] GetDirectories(string path, string searchPattern) => DomainFileSystem.Current.Directory.GetDirectories(path, searchPattern);

    /// <inheritdoc cref="Directory.GetDirectories(string, string, SearchOption)"/>
    public static string[] GetDirectories(string path, string searchPattern, SearchOption searchOption) => DomainFileSystem.Current.Directory.GetDirectories(path, searchPattern, searchOption);

    /// <inheritdoc cref="Directory.GetDirectories(string, string, EnumerationOptions)"/>
    public static string[] GetDirectories(string path, string searchPattern, EnumerationOptions enumerationOptions) => DomainFileSystem.Current.Directory.GetDirectories(path, searchPattern, enumerationOptions);

    /// <inheritdoc cref="Directory.GetFileSystemEntries(string)"/>
    public static string[] GetFileSystemEntries(string path) => DomainFileSystem.Current.Directory.GetFileSystemEntries(path);

    /// <inheritdoc cref="Directory.GetFileSystemEntries(string, string)"/>
    public static string[] GetFileSystemEntries(string path, string searchPattern) => DomainFileSystem.Current.Directory.GetFileSystemEntries(path, searchPattern);

    /// <inheritdoc cref="Directory.GetFileSystemEntries(string, string, SearchOption)"/>
    public static string[] GetFileSystemEntries(string path, string searchPattern, SearchOption searchOption) => DomainFileSystem.Current.Directory.GetFileSystemEntries(path, searchPattern, searchOption);

    /// <inheritdoc cref="Directory.GetFileSystemEntries(string, string, EnumerationOptions)"/>
    public static string[] GetFileSystemEntries(string path, string searchPattern, EnumerationOptions enumerationOptions) => DomainFileSystem.Current.Directory.GetFileSystemEntries(path, searchPattern, enumerationOptions);
}
