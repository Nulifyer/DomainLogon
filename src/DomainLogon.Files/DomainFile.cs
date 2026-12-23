using System.Text;

namespace DomainLogon.Files;

/// <summary>
/// File operations for the current <see cref="KerberosContext"/>, with the names, behavior and exceptions of <see cref="File"/>.
/// Use them inside a <c>using (kerberos.Use())</c> block. Outside one, they use the identity of the process.
/// </summary>
public static class DomainFile
{
    // --- Existence, attributes and times ---

    /// <summary>
    /// True when the path is a file that this account can see. Unlike System.IO, a failed sign-in or an unreachable server is an exception,
    /// because "false" would then be a guess.
    /// </summary>
    /// <param name="path">The file.</param>
    public static bool Exists(string? path) => DomainFileSystem.Current.File.Exists(path);

    /// <inheritdoc cref="Exists"/>
    /// <param name="path">The file.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public static Task<bool> ExistsAsync(string? path, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.ExistsAsync(path, cancellationToken);

    /// <inheritdoc cref="File.GetAttributes(string)"/>
    public static FileAttributes GetAttributes(string path) => DomainFileSystem.Current.File.GetAttributes(path);

    /// <inheritdoc cref="File.GetAttributes(string)"/>
    public static Task<FileAttributes> GetAttributesAsync(string path, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.GetAttributesAsync(path, cancellationToken);

    /// <inheritdoc cref="File.SetAttributes(string, FileAttributes)"/>
    public static void SetAttributes(string path, FileAttributes fileAttributes) => DomainFileSystem.Current.File.SetAttributes(path, fileAttributes);

    /// <inheritdoc cref="File.SetAttributes(string, FileAttributes)"/>
    public static Task SetAttributesAsync(string path, FileAttributes fileAttributes, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.SetAttributesAsync(path, fileAttributes, cancellationToken);

    /// <inheritdoc cref="File.GetCreationTime(string)"/>
    public static DateTime GetCreationTime(string path) => DomainFileSystem.Current.File.GetCreationTime(path);

    /// <inheritdoc cref="File.GetCreationTimeUtc(string)"/>
    public static DateTime GetCreationTimeUtc(string path) => DomainFileSystem.Current.File.GetCreationTimeUtc(path);

    /// <inheritdoc cref="File.SetCreationTime(string, DateTime)"/>
    public static void SetCreationTime(string path, DateTime creationTime) => DomainFileSystem.Current.File.SetCreationTime(path, creationTime);

    /// <inheritdoc cref="File.SetCreationTimeUtc(string, DateTime)"/>
    public static void SetCreationTimeUtc(string path, DateTime creationTimeUtc) => DomainFileSystem.Current.File.SetCreationTimeUtc(path, creationTimeUtc);

    /// <inheritdoc cref="File.GetLastAccessTime(string)"/>
    public static DateTime GetLastAccessTime(string path) => DomainFileSystem.Current.File.GetLastAccessTime(path);

    /// <inheritdoc cref="File.GetLastAccessTimeUtc(string)"/>
    public static DateTime GetLastAccessTimeUtc(string path) => DomainFileSystem.Current.File.GetLastAccessTimeUtc(path);

    /// <inheritdoc cref="File.SetLastAccessTime(string, DateTime)"/>
    public static void SetLastAccessTime(string path, DateTime lastAccessTime) => DomainFileSystem.Current.File.SetLastAccessTime(path, lastAccessTime);

    /// <inheritdoc cref="File.SetLastAccessTimeUtc(string, DateTime)"/>
    public static void SetLastAccessTimeUtc(string path, DateTime lastAccessTimeUtc) => DomainFileSystem.Current.File.SetLastAccessTimeUtc(path, lastAccessTimeUtc);

    /// <inheritdoc cref="File.GetLastWriteTime(string)"/>
    public static DateTime GetLastWriteTime(string path) => DomainFileSystem.Current.File.GetLastWriteTime(path);

    /// <inheritdoc cref="File.GetLastWriteTimeUtc(string)"/>
    public static DateTime GetLastWriteTimeUtc(string path) => DomainFileSystem.Current.File.GetLastWriteTimeUtc(path);

    /// <inheritdoc cref="File.SetLastWriteTime(string, DateTime)"/>
    public static void SetLastWriteTime(string path, DateTime lastWriteTime) => DomainFileSystem.Current.File.SetLastWriteTime(path, lastWriteTime);

    /// <inheritdoc cref="File.SetLastWriteTimeUtc(string, DateTime)"/>
    public static void SetLastWriteTimeUtc(string path, DateTime lastWriteTimeUtc) => DomainFileSystem.Current.File.SetLastWriteTimeUtc(path, lastWriteTimeUtc);

    // --- Opening ---

    /// <inheritdoc cref="File.Open(string, FileMode)"/>
    public static Stream Open(string path, FileMode mode) => DomainFileSystem.Current.File.Open(path, mode);

    /// <inheritdoc cref="File.Open(string, FileMode, FileAccess)"/>
    public static Stream Open(string path, FileMode mode, FileAccess access) => DomainFileSystem.Current.File.Open(path, mode, access);

    /// <inheritdoc cref="File.Open(string, FileMode, FileAccess, FileShare)"/>
    public static Stream Open(string path, FileMode mode, FileAccess access, FileShare share) => DomainFileSystem.Current.File.Open(path, mode, access, share);

    /// <summary>Opens a file. <see cref="FileStreamOptions.PreallocationSize"/> has no effect on a share.</summary>
    /// <param name="path">The file.</param>
    /// <param name="options">How to open it.</param>
    public static Stream Open(string path, FileStreamOptions options) => DomainFileSystem.Current.File.Open(path, options);

    /// <inheritdoc cref="File.Open(string, FileMode, FileAccess, FileShare)"/>
    public static Task<Stream> OpenAsync(string path, FileMode mode, FileAccess access = FileAccess.ReadWrite, FileShare share = FileShare.None, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.OpenAsync(path, mode, access, share, cancellationToken);

    /// <inheritdoc cref="Open(string, FileStreamOptions)"/>
    /// <param name="path">The file.</param>
    /// <param name="options">How to open it.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public static Task<Stream> OpenAsync(string path, FileStreamOptions options, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.OpenAsync(path, options, cancellationToken);

    /// <inheritdoc cref="File.OpenRead(string)"/>
    public static Stream OpenRead(string path) => DomainFileSystem.Current.File.OpenRead(path);

    /// <inheritdoc cref="File.OpenRead(string)"/>
    public static Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.OpenReadAsync(path, cancellationToken);

    /// <inheritdoc cref="File.OpenWrite(string)"/>
    public static Stream OpenWrite(string path) => DomainFileSystem.Current.File.OpenWrite(path);

    /// <inheritdoc cref="File.OpenWrite(string)"/>
    public static Task<Stream> OpenWriteAsync(string path, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.OpenWriteAsync(path, cancellationToken);

    /// <inheritdoc cref="File.Create(string)"/>
    public static Stream Create(string path) => DomainFileSystem.Current.File.Create(path);

    /// <inheritdoc cref="File.Create(string)"/>
    public static Task<Stream> CreateAsync(string path, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.CreateAsync(path, cancellationToken);

    /// <inheritdoc cref="File.OpenText(string)"/>
    public static StreamReader OpenText(string path) => DomainFileSystem.Current.File.OpenText(path);

    /// <inheritdoc cref="File.OpenText(string)"/>
    public static Task<StreamReader> OpenTextAsync(string path, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.OpenTextAsync(path, cancellationToken);

    /// <inheritdoc cref="File.CreateText(string)"/>
    public static StreamWriter CreateText(string path) => DomainFileSystem.Current.File.CreateText(path);

    /// <inheritdoc cref="File.CreateText(string)"/>
    public static Task<StreamWriter> CreateTextAsync(string path, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.CreateTextAsync(path, cancellationToken);

    /// <inheritdoc cref="File.AppendText(string)"/>
    public static StreamWriter AppendText(string path) => DomainFileSystem.Current.File.AppendText(path);

    /// <inheritdoc cref="File.AppendText(string)"/>
    public static Task<StreamWriter> AppendTextAsync(string path, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.AppendTextAsync(path, cancellationToken);

    // --- Whole files ---

    /// <inheritdoc cref="File.ReadAllBytes(string)"/>
    public static byte[] ReadAllBytes(string path) => DomainFileSystem.Current.File.ReadAllBytes(path);

    /// <inheritdoc cref="File.ReadAllBytesAsync(string, CancellationToken)"/>
    public static Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.ReadAllBytesAsync(path, cancellationToken);

    /// <inheritdoc cref="File.ReadAllText(string)"/>
    public static string ReadAllText(string path) => DomainFileSystem.Current.File.ReadAllText(path);

    /// <inheritdoc cref="File.ReadAllText(string, Encoding)"/>
    public static string ReadAllText(string path, Encoding encoding) => DomainFileSystem.Current.File.ReadAllText(path, encoding);

    /// <inheritdoc cref="File.ReadAllTextAsync(string, CancellationToken)"/>
    public static Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.ReadAllTextAsync(path, cancellationToken);

    /// <inheritdoc cref="File.ReadAllTextAsync(string, Encoding, CancellationToken)"/>
    public static Task<string> ReadAllTextAsync(string path, Encoding encoding, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.ReadAllTextAsync(path, encoding, cancellationToken);

    /// <inheritdoc cref="File.ReadAllLines(string)"/>
    public static string[] ReadAllLines(string path) => DomainFileSystem.Current.File.ReadAllLines(path);

    /// <inheritdoc cref="File.ReadAllLines(string, Encoding)"/>
    public static string[] ReadAllLines(string path, Encoding encoding) => DomainFileSystem.Current.File.ReadAllLines(path, encoding);

    /// <inheritdoc cref="File.ReadAllLinesAsync(string, CancellationToken)"/>
    public static Task<string[]> ReadAllLinesAsync(string path, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.ReadAllLinesAsync(path, cancellationToken);

    /// <inheritdoc cref="File.ReadAllLinesAsync(string, Encoding, CancellationToken)"/>
    public static Task<string[]> ReadAllLinesAsync(string path, Encoding encoding, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.ReadAllLinesAsync(path, encoding, cancellationToken);

    /// <inheritdoc cref="File.ReadLines(string)"/>
    public static IEnumerable<string> ReadLines(string path) => DomainFileSystem.Current.File.ReadLines(path);

    /// <inheritdoc cref="File.ReadLines(string, Encoding)"/>
    public static IEnumerable<string> ReadLines(string path, Encoding encoding) => DomainFileSystem.Current.File.ReadLines(path, encoding);

    /// <inheritdoc cref="File.ReadLinesAsync(string, CancellationToken)"/>
    public static IAsyncEnumerable<string> ReadLinesAsync(string path, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.ReadLinesAsync(path, cancellationToken);

    /// <inheritdoc cref="File.ReadLinesAsync(string, Encoding, CancellationToken)"/>
    public static IAsyncEnumerable<string> ReadLinesAsync(string path, Encoding encoding, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.ReadLinesAsync(path, encoding, cancellationToken);

    /// <inheritdoc cref="File.WriteAllBytes(string, byte[])"/>
    public static void WriteAllBytes(string path, byte[] bytes) => DomainFileSystem.Current.File.WriteAllBytes(path, bytes);

    /// <inheritdoc cref="File.WriteAllBytesAsync(string, byte[], CancellationToken)"/>
    public static Task WriteAllBytesAsync(string path, byte[] bytes, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.WriteAllBytesAsync(path, bytes, cancellationToken);

    /// <summary>Appends bytes to a file, and creates it when it does not exist.</summary>
    /// <param name="path">The file.</param>
    /// <param name="bytes">What to append.</param>
    public static void AppendAllBytes(string path, byte[] bytes) => DomainFileSystem.Current.File.AppendAllBytes(path, bytes);

    /// <summary>Appends bytes to a file, and creates it when it does not exist.</summary>
    /// <param name="path">The file.</param>
    /// <param name="bytes">What to append.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public static Task AppendAllBytesAsync(string path, byte[] bytes, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.AppendAllBytesAsync(path, bytes, cancellationToken);

    /// <inheritdoc cref="File.WriteAllText(string, string)"/>
    public static void WriteAllText(string path, string? contents) => DomainFileSystem.Current.File.WriteAllText(path, contents);

    /// <inheritdoc cref="File.WriteAllText(string, string, Encoding)"/>
    public static void WriteAllText(string path, string? contents, Encoding encoding) => DomainFileSystem.Current.File.WriteAllText(path, contents, encoding);

    /// <inheritdoc cref="File.WriteAllTextAsync(string, string, CancellationToken)"/>
    public static Task WriteAllTextAsync(string path, string? contents, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.WriteAllTextAsync(path, contents, cancellationToken);

    /// <inheritdoc cref="File.WriteAllTextAsync(string, string, Encoding, CancellationToken)"/>
    public static Task WriteAllTextAsync(string path, string? contents, Encoding encoding, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.WriteAllTextAsync(path, contents, encoding, cancellationToken);

    /// <inheritdoc cref="File.AppendAllText(string, string)"/>
    public static void AppendAllText(string path, string? contents) => DomainFileSystem.Current.File.AppendAllText(path, contents);

    /// <inheritdoc cref="File.AppendAllText(string, string, Encoding)"/>
    public static void AppendAllText(string path, string? contents, Encoding encoding) => DomainFileSystem.Current.File.AppendAllText(path, contents, encoding);

    /// <inheritdoc cref="File.AppendAllTextAsync(string, string, CancellationToken)"/>
    public static Task AppendAllTextAsync(string path, string? contents, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.AppendAllTextAsync(path, contents, cancellationToken);

    /// <inheritdoc cref="File.AppendAllTextAsync(string, string, Encoding, CancellationToken)"/>
    public static Task AppendAllTextAsync(string path, string? contents, Encoding encoding, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.AppendAllTextAsync(path, contents, encoding, cancellationToken);

    /// <inheritdoc cref="File.WriteAllLines(string, IEnumerable{string})"/>
    public static void WriteAllLines(string path, IEnumerable<string> contents) => DomainFileSystem.Current.File.WriteAllLines(path, contents);

    /// <inheritdoc cref="File.WriteAllLines(string, IEnumerable{string}, Encoding)"/>
    public static void WriteAllLines(string path, IEnumerable<string> contents, Encoding encoding) => DomainFileSystem.Current.File.WriteAllLines(path, contents, encoding);

    /// <inheritdoc cref="File.WriteAllLinesAsync(string, IEnumerable{string}, CancellationToken)"/>
    public static Task WriteAllLinesAsync(string path, IEnumerable<string> contents, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.WriteAllLinesAsync(path, contents, cancellationToken);

    /// <inheritdoc cref="File.WriteAllLinesAsync(string, IEnumerable{string}, Encoding, CancellationToken)"/>
    public static Task WriteAllLinesAsync(string path, IEnumerable<string> contents, Encoding encoding, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.WriteAllLinesAsync(path, contents, encoding, cancellationToken);

    /// <inheritdoc cref="File.AppendAllLines(string, IEnumerable{string})"/>
    public static void AppendAllLines(string path, IEnumerable<string> contents) => DomainFileSystem.Current.File.AppendAllLines(path, contents);

    /// <inheritdoc cref="File.AppendAllLines(string, IEnumerable{string}, Encoding)"/>
    public static void AppendAllLines(string path, IEnumerable<string> contents, Encoding encoding) => DomainFileSystem.Current.File.AppendAllLines(path, contents, encoding);

    /// <inheritdoc cref="File.AppendAllLinesAsync(string, IEnumerable{string}, CancellationToken)"/>
    public static Task AppendAllLinesAsync(string path, IEnumerable<string> contents, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.AppendAllLinesAsync(path, contents, cancellationToken);

    /// <inheritdoc cref="File.AppendAllLinesAsync(string, IEnumerable{string}, Encoding, CancellationToken)"/>
    public static Task AppendAllLinesAsync(string path, IEnumerable<string> contents, Encoding encoding, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.AppendAllLinesAsync(path, contents, encoding, cancellationToken);

    // --- Copying, moving and deleting ---

    /// <summary>Copies a file with its last write time and attributes. The two paths can be on different shares or local, in any combination.</summary>
    /// <param name="sourceFileName">The file to copy.</param>
    /// <param name="destFileName">The new file. It must not exist.</param>
    public static void Copy(string sourceFileName, string destFileName) => DomainFileSystem.Current.File.Copy(sourceFileName, destFileName);

    /// <inheritdoc cref="Copy(string, string)"/>
    /// <param name="sourceFileName">The file to copy.</param>
    /// <param name="destFileName">The new file.</param>
    /// <param name="overwrite">Whether to replace a file that exists.</param>
    public static void Copy(string sourceFileName, string destFileName, bool overwrite) => DomainFileSystem.Current.File.Copy(sourceFileName, destFileName, overwrite);

    /// <inheritdoc cref="Copy(string, string)"/>
    /// <param name="sourceFileName">The file to copy.</param>
    /// <param name="destFileName">The new file.</param>
    /// <param name="overwrite">Whether to replace a file that exists.</param>
    /// <param name="cancellationToken">Stops the copy and removes the unfinished file.</param>
    public static Task CopyAsync(string sourceFileName, string destFileName, bool overwrite = false, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.CopyAsync(sourceFileName, destFileName, overwrite, cancellationToken);

    /// <summary>Moves or renames a file. Within one share this is a single step. Otherwise the file is copied and then deleted.</summary>
    /// <param name="sourceFileName">The file to move.</param>
    /// <param name="destFileName">The new path. It must not exist.</param>
    public static void Move(string sourceFileName, string destFileName) => DomainFileSystem.Current.File.Move(sourceFileName, destFileName);

    /// <inheritdoc cref="Move(string, string)"/>
    /// <param name="sourceFileName">The file to move.</param>
    /// <param name="destFileName">The new path.</param>
    /// <param name="overwrite">Whether to replace a file that exists.</param>
    public static void Move(string sourceFileName, string destFileName, bool overwrite) => DomainFileSystem.Current.File.Move(sourceFileName, destFileName, overwrite);

    /// <inheritdoc cref="Move(string, string)"/>
    /// <param name="sourceFileName">The file to move.</param>
    /// <param name="destFileName">The new path.</param>
    /// <param name="overwrite">Whether to replace a file that exists.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public static Task MoveAsync(string sourceFileName, string destFileName, bool overwrite = false, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.MoveAsync(sourceFileName, destFileName, overwrite, cancellationToken);

    /// <inheritdoc cref="File.Delete(string)"/>
    public static void Delete(string path) => DomainFileSystem.Current.File.Delete(path);

    /// <inheritdoc cref="File.Delete(string)"/>
    public static Task DeleteAsync(string path, CancellationToken cancellationToken = default) => DomainFileSystem.Current.File.DeleteAsync(path, cancellationToken);
}
