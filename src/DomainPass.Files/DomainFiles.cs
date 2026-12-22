using System.Runtime.CompilerServices;
using System.Text;
using DomainPass.Files.Backends;
using DomainPass.Files.Protocol;

namespace DomainPass.Files;

/// <summary>
/// File operations, with the names, behavior and exceptions of <see cref="File"/>. Get it from <see cref="DomainFileSystem.File"/>.
/// The asynchronous form of each operation does not block a thread while it waits for the network.
/// </summary>
public sealed class DomainFiles
{
    // What GetLastWriteTime returns for a file that does not exist, in System.IO too.
    private static readonly DateTimeOffset NoTime = DateTimeOffset.FromFileTime(0);
    private readonly DomainFileSystem system;

    internal DomainFiles(DomainFileSystem system) => this.system = system;

    // --- Existence, attributes and times ---

    /// <summary>
    /// True when the path is a file that this account can see. Unlike System.IO, a failed sign-in or an unreachable server is an exception,
    /// because "false" would then be a guess.
    /// </summary>
    /// <param name="path">The file.</param>
    public bool Exists(string? path) => Blocking.Run(() => ExistsAsync(path));

    /// <inheritdoc cref="Exists"/>
    /// <param name="path">The file.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task<bool> ExistsAsync(string? path, CancellationToken cancellationToken = default) =>
        !string.IsNullOrEmpty(path)
        && !DomainPath.IsSeparator(path[^1])
        && await system.For(path).FindAsync(path, cancellationToken).ConfigureAwait(false) is { IsDirectory: false };

    /// <inheritdoc cref="File.GetAttributes(string)"/>
    public FileAttributes GetAttributes(string path) => Blocking.Run(() => GetAttributesAsync(path));

    /// <inheritdoc cref="File.GetAttributes(string)"/>
    public async Task<FileAttributes> GetAttributesAsync(string path, CancellationToken cancellationToken = default) =>
        (await GetEntryAsync(path, cancellationToken).ConfigureAwait(false)).Attributes;

    /// <inheritdoc cref="File.SetAttributes(string, FileAttributes)"/>
    public void SetAttributes(string path, FileAttributes fileAttributes) => Blocking.Run(() => SetAttributesAsync(path, fileAttributes));

    /// <inheritdoc cref="File.SetAttributes(string, FileAttributes)"/>
    public Task SetAttributesAsync(string path, FileAttributes fileAttributes, CancellationToken cancellationToken = default) =>
        system.For(path).SetAsync(path, fileAttributes, null, null, null, cancellationToken);

    /// <inheritdoc cref="File.GetCreationTime(string)"/>
    public DateTime GetCreationTime(string path) => GetTimes(path).CreatedAt.LocalDateTime;

    /// <inheritdoc cref="File.GetCreationTimeUtc(string)"/>
    public DateTime GetCreationTimeUtc(string path) => GetTimes(path).CreatedAt.UtcDateTime;

    /// <inheritdoc cref="File.SetCreationTime(string, DateTime)"/>
    public void SetCreationTime(string path, DateTime creationTime) => SetTimes(path, creationTime.ToUniversalTime(), null, null);

    /// <inheritdoc cref="File.SetCreationTimeUtc(string, DateTime)"/>
    public void SetCreationTimeUtc(string path, DateTime creationTimeUtc) => SetTimes(path, AsUtc(creationTimeUtc), null, null);

    /// <inheritdoc cref="File.GetLastAccessTime(string)"/>
    public DateTime GetLastAccessTime(string path) => GetTimes(path).AccessedAt.LocalDateTime;

    /// <inheritdoc cref="File.GetLastAccessTimeUtc(string)"/>
    public DateTime GetLastAccessTimeUtc(string path) => GetTimes(path).AccessedAt.UtcDateTime;

    /// <inheritdoc cref="File.SetLastAccessTime(string, DateTime)"/>
    public void SetLastAccessTime(string path, DateTime lastAccessTime) => SetTimes(path, null, lastAccessTime.ToUniversalTime(), null);

    /// <inheritdoc cref="File.SetLastAccessTimeUtc(string, DateTime)"/>
    public void SetLastAccessTimeUtc(string path, DateTime lastAccessTimeUtc) => SetTimes(path, null, AsUtc(lastAccessTimeUtc), null);

    /// <inheritdoc cref="File.GetLastWriteTime(string)"/>
    public DateTime GetLastWriteTime(string path) => GetTimes(path).WrittenAt.LocalDateTime;

    /// <inheritdoc cref="File.GetLastWriteTimeUtc(string)"/>
    public DateTime GetLastWriteTimeUtc(string path) => GetTimes(path).WrittenAt.UtcDateTime;

    /// <inheritdoc cref="File.SetLastWriteTime(string, DateTime)"/>
    public void SetLastWriteTime(string path, DateTime lastWriteTime) => SetTimes(path, null, null, lastWriteTime.ToUniversalTime());

    /// <inheritdoc cref="File.SetLastWriteTimeUtc(string, DateTime)"/>
    public void SetLastWriteTimeUtc(string path, DateTime lastWriteTimeUtc) => SetTimes(path, null, null, AsUtc(lastWriteTimeUtc));

    // --- Opening ---

    /// <inheritdoc cref="File.Open(string, FileMode)"/>
    public Stream Open(string path, FileMode mode) => Open(path, mode, mode == FileMode.Append ? FileAccess.Write : FileAccess.ReadWrite, FileShare.None);

    /// <inheritdoc cref="File.Open(string, FileMode, FileAccess)"/>
    public Stream Open(string path, FileMode mode, FileAccess access) => Open(path, mode, access, FileShare.None);

    /// <inheritdoc cref="File.Open(string, FileMode, FileAccess, FileShare)"/>
    public Stream Open(string path, FileMode mode, FileAccess access, FileShare share) => Open(path, new FileStreamOptions { Mode = mode, Access = access, Share = share });

    /// <summary>Opens a file. <see cref="FileStreamOptions.PreallocationSize"/> has no effect on a share.</summary>
    /// <param name="path">The file.</param>
    /// <param name="options">How to open it.</param>
    public Stream Open(string path, FileStreamOptions options) => Blocking.Run(() => OpenAsync(path, options));

    /// <inheritdoc cref="File.Open(string, FileMode, FileAccess, FileShare)"/>
    public Task<Stream> OpenAsync(string path, FileMode mode, FileAccess access = FileAccess.ReadWrite, FileShare share = FileShare.None, CancellationToken cancellationToken = default) =>
        OpenAsync(path, new FileStreamOptions { Mode = mode, Access = access, Share = share }, cancellationToken);

    /// <inheritdoc cref="Open(string, FileStreamOptions)"/>
    /// <param name="path">The file.</param>
    /// <param name="options">How to open it.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task<Stream> OpenAsync(string path, FileStreamOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var needsWrite = options.Mode is FileMode.CreateNew or FileMode.Create or FileMode.Truncate or FileMode.Append;
        if ((needsWrite && !options.Access.HasFlag(FileAccess.Write)) || (options.Mode == FileMode.Append && options.Access.HasFlag(FileAccess.Read)))
        {
            throw new ArgumentException($"FileMode.{options.Mode} cannot be used with FileAccess.{options.Access}.", nameof(options));
        }

        return system.For(path).OpenAsync(path, options, cancellationToken);
    }

    /// <inheritdoc cref="File.OpenRead(string)"/>
    public Stream OpenRead(string path) => Blocking.Run(() => OpenReadAsync(path));

    /// <inheritdoc cref="File.OpenRead(string)"/>
    public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default) =>
        OpenAsync(path, FileMode.Open, FileAccess.Read, FileShare.Read, cancellationToken);

    /// <inheritdoc cref="File.OpenWrite(string)"/>
    public Stream OpenWrite(string path) => Blocking.Run(() => OpenWriteAsync(path));

    /// <inheritdoc cref="File.OpenWrite(string)"/>
    public Task<Stream> OpenWriteAsync(string path, CancellationToken cancellationToken = default) =>
        OpenAsync(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, cancellationToken);

    /// <inheritdoc cref="File.Create(string)"/>
    public Stream Create(string path) => Blocking.Run(() => CreateAsync(path));

    /// <inheritdoc cref="File.Create(string)"/>
    public Task<Stream> CreateAsync(string path, CancellationToken cancellationToken = default) =>
        OpenAsync(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, cancellationToken);

    /// <inheritdoc cref="File.OpenText(string)"/>
    public StreamReader OpenText(string path) => new(OpenRead(path));

    /// <inheritdoc cref="File.OpenText(string)"/>
    public async Task<StreamReader> OpenTextAsync(string path, CancellationToken cancellationToken = default) =>
        new(await OpenReadAsync(path, cancellationToken).ConfigureAwait(false));

    /// <inheritdoc cref="File.CreateText(string)"/>
    public StreamWriter CreateText(string path) => Blocking.Run(() => CreateTextAsync(path));

    /// <inheritdoc cref="File.CreateText(string)"/>
    public Task<StreamWriter> CreateTextAsync(string path, CancellationToken cancellationToken = default) =>
        OpenWriterAsync(path, FileMode.Create, null, cancellationToken);

    /// <inheritdoc cref="File.AppendText(string)"/>
    public StreamWriter AppendText(string path) => Blocking.Run(() => AppendTextAsync(path));

    /// <inheritdoc cref="File.AppendText(string)"/>
    public Task<StreamWriter> AppendTextAsync(string path, CancellationToken cancellationToken = default) =>
        OpenWriterAsync(path, FileMode.Append, null, cancellationToken);

    // --- Whole files ---

    /// <inheritdoc cref="File.ReadAllBytes(string)"/>
    public byte[] ReadAllBytes(string path) => Blocking.Run(() => ReadAllBytesAsync(path));

    /// <inheritdoc cref="File.ReadAllBytesAsync(string, CancellationToken)"/>
    public async Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = await OpenReadAsync(path, cancellationToken).ConfigureAwait(false);
        if (stream.Length > Array.MaxLength)
        {
            throw new IOException("The file is too long. This operation is currently limited to supporting files less than 2 gigabytes in size.");
        }

        var content = new byte[stream.Length];
        var count = await stream.ReadAtLeastAsync(content, content.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        return count == content.Length ? content : content[..count];
    }

    /// <inheritdoc cref="File.ReadAllText(string)"/>
    public string ReadAllText(string path) => ReadAllText(path, Encoding.UTF8);

    /// <inheritdoc cref="File.ReadAllText(string, Encoding)"/>
    public string ReadAllText(string path, Encoding encoding) => Blocking.Run(() => ReadAllTextAsync(path, encoding));

    /// <inheritdoc cref="File.ReadAllTextAsync(string, CancellationToken)"/>
    public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default) => ReadAllTextAsync(path, Encoding.UTF8, cancellationToken);

    /// <inheritdoc cref="File.ReadAllTextAsync(string, Encoding, CancellationToken)"/>
    public async Task<string> ReadAllTextAsync(string path, Encoding encoding, CancellationToken cancellationToken = default)
    {
        using var reader = await OpenReaderAsync(path, encoding, cancellationToken).ConfigureAwait(false);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc cref="File.ReadAllLines(string)"/>
    public string[] ReadAllLines(string path) => ReadAllLines(path, Encoding.UTF8);

    /// <inheritdoc cref="File.ReadAllLines(string, Encoding)"/>
    public string[] ReadAllLines(string path, Encoding encoding) => Blocking.Run(() => ReadAllLinesAsync(path, encoding));

    /// <inheritdoc cref="File.ReadAllLinesAsync(string, CancellationToken)"/>
    public Task<string[]> ReadAllLinesAsync(string path, CancellationToken cancellationToken = default) => ReadAllLinesAsync(path, Encoding.UTF8, cancellationToken);

    /// <inheritdoc cref="File.ReadAllLinesAsync(string, Encoding, CancellationToken)"/>
    public async Task<string[]> ReadAllLinesAsync(string path, Encoding encoding, CancellationToken cancellationToken = default)
    {
        var lines = new List<string>();
        await foreach (var line in ReadLinesAsync(path, encoding, cancellationToken).ConfigureAwait(false))
        {
            lines.Add(line);
        }

        return [.. lines];
    }

    /// <inheritdoc cref="File.ReadLines(string)"/>
    public IEnumerable<string> ReadLines(string path) => ReadLines(path, Encoding.UTF8);

    /// <inheritdoc cref="File.ReadLines(string, Encoding)"/>
    public IEnumerable<string> ReadLines(string path, Encoding encoding)
    {
        // Opened here and not on the first line, so that a missing file is reported by this call.
        return Read(Blocking.Run(() => OpenReaderAsync(path, encoding, CancellationToken.None)));

        static IEnumerable<string> Read(StreamReader reader)
        {
            using (reader)
            {
                while (reader.ReadLine() is { } line)
                {
                    yield return line;
                }
            }
        }
    }

    /// <inheritdoc cref="File.ReadLinesAsync(string, CancellationToken)"/>
    public IAsyncEnumerable<string> ReadLinesAsync(string path, CancellationToken cancellationToken = default) => ReadLinesAsync(path, Encoding.UTF8, cancellationToken);

    /// <inheritdoc cref="File.ReadLinesAsync(string, Encoding, CancellationToken)"/>
    public async IAsyncEnumerable<string> ReadLinesAsync(string path, Encoding encoding, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var reader = await OpenReaderAsync(path, encoding, cancellationToken).ConfigureAwait(false);
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            yield return line;
        }
    }

    /// <inheritdoc cref="File.WriteAllBytes(string, byte[])"/>
    public void WriteAllBytes(string path, byte[] bytes) => Blocking.Run(() => WriteAllBytesAsync(path, bytes));

    /// <inheritdoc cref="File.WriteAllBytesAsync(string, byte[], CancellationToken)"/>
    public Task WriteAllBytesAsync(string path, byte[] bytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return WriteAsync(path, FileMode.Create, bytes, cancellationToken);
    }

    /// <summary>Appends bytes to a file, and creates it when it does not exist.</summary>
    /// <param name="path">The file.</param>
    /// <param name="bytes">What to append.</param>
    public void AppendAllBytes(string path, byte[] bytes) => Blocking.Run(() => AppendAllBytesAsync(path, bytes));

    /// <summary>Appends bytes to a file, and creates it when it does not exist.</summary>
    /// <param name="path">The file.</param>
    /// <param name="bytes">What to append.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public Task AppendAllBytesAsync(string path, byte[] bytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return WriteAsync(path, FileMode.Append, bytes, cancellationToken);
    }

    /// <inheritdoc cref="File.WriteAllText(string, string)"/>
    public void WriteAllText(string path, string? contents) => Blocking.Run(() => WriteTextAsync(path, FileMode.Create, contents, null, default));

    /// <inheritdoc cref="File.WriteAllText(string, string, Encoding)"/>
    public void WriteAllText(string path, string? contents, Encoding encoding) => Blocking.Run(() => WriteAllTextAsync(path, contents, encoding));

    /// <inheritdoc cref="File.WriteAllTextAsync(string, string, CancellationToken)"/>
    public Task WriteAllTextAsync(string path, string? contents, CancellationToken cancellationToken = default) =>
        WriteTextAsync(path, FileMode.Create, contents, null, cancellationToken);

    /// <inheritdoc cref="File.WriteAllTextAsync(string, string, Encoding, CancellationToken)"/>
    public Task WriteAllTextAsync(string path, string? contents, Encoding encoding, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        return WriteTextAsync(path, FileMode.Create, contents, encoding, cancellationToken);
    }

    /// <inheritdoc cref="File.AppendAllText(string, string)"/>
    public void AppendAllText(string path, string? contents) => Blocking.Run(() => WriteTextAsync(path, FileMode.Append, contents, null, default));

    /// <inheritdoc cref="File.AppendAllText(string, string, Encoding)"/>
    public void AppendAllText(string path, string? contents, Encoding encoding) => Blocking.Run(() => AppendAllTextAsync(path, contents, encoding));

    /// <inheritdoc cref="File.AppendAllTextAsync(string, string, CancellationToken)"/>
    public Task AppendAllTextAsync(string path, string? contents, CancellationToken cancellationToken = default) =>
        WriteTextAsync(path, FileMode.Append, contents, null, cancellationToken);

    /// <inheritdoc cref="File.AppendAllTextAsync(string, string, Encoding, CancellationToken)"/>
    public Task AppendAllTextAsync(string path, string? contents, Encoding encoding, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        return WriteTextAsync(path, FileMode.Append, contents, encoding, cancellationToken);
    }

    /// <inheritdoc cref="File.WriteAllLines(string, IEnumerable{string})"/>
    public void WriteAllLines(string path, IEnumerable<string> contents) => Blocking.Run(() => WriteLinesAsync(path, FileMode.Create, contents, null, default));

    /// <inheritdoc cref="File.WriteAllLines(string, IEnumerable{string}, Encoding)"/>
    public void WriteAllLines(string path, IEnumerable<string> contents, Encoding encoding) => Blocking.Run(() => WriteAllLinesAsync(path, contents, encoding));

    /// <inheritdoc cref="File.WriteAllLinesAsync(string, IEnumerable{string}, CancellationToken)"/>
    public Task WriteAllLinesAsync(string path, IEnumerable<string> contents, CancellationToken cancellationToken = default) =>
        WriteLinesAsync(path, FileMode.Create, contents, null, cancellationToken);

    /// <inheritdoc cref="File.WriteAllLinesAsync(string, IEnumerable{string}, Encoding, CancellationToken)"/>
    public Task WriteAllLinesAsync(string path, IEnumerable<string> contents, Encoding encoding, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        return WriteLinesAsync(path, FileMode.Create, contents, encoding, cancellationToken);
    }

    /// <inheritdoc cref="File.AppendAllLines(string, IEnumerable{string})"/>
    public void AppendAllLines(string path, IEnumerable<string> contents) => Blocking.Run(() => WriteLinesAsync(path, FileMode.Append, contents, null, default));

    /// <inheritdoc cref="File.AppendAllLines(string, IEnumerable{string}, Encoding)"/>
    public void AppendAllLines(string path, IEnumerable<string> contents, Encoding encoding) => Blocking.Run(() => AppendAllLinesAsync(path, contents, encoding));

    /// <inheritdoc cref="File.AppendAllLinesAsync(string, IEnumerable{string}, CancellationToken)"/>
    public Task AppendAllLinesAsync(string path, IEnumerable<string> contents, CancellationToken cancellationToken = default) =>
        WriteLinesAsync(path, FileMode.Append, contents, null, cancellationToken);

    /// <inheritdoc cref="File.AppendAllLinesAsync(string, IEnumerable{string}, Encoding, CancellationToken)"/>
    public Task AppendAllLinesAsync(string path, IEnumerable<string> contents, Encoding encoding, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        return WriteLinesAsync(path, FileMode.Append, contents, encoding, cancellationToken);
    }

    // --- Copying, moving and deleting ---

    /// <summary>Copies a file with its last write time and attributes. The two paths can be on different shares or local, in any combination.</summary>
    /// <param name="sourceFileName">The file to copy.</param>
    /// <param name="destFileName">The new file. It must not exist.</param>
    public void Copy(string sourceFileName, string destFileName) => Copy(sourceFileName, destFileName, overwrite: false);

    /// <inheritdoc cref="Copy(string, string)"/>
    /// <param name="sourceFileName">The file to copy.</param>
    /// <param name="destFileName">The new file.</param>
    /// <param name="overwrite">Whether to replace a file that exists.</param>
    public void Copy(string sourceFileName, string destFileName, bool overwrite) => Blocking.Run(() => CopyAsync(sourceFileName, destFileName, overwrite));

    /// <inheritdoc cref="Copy(string, string)"/>
    /// <param name="sourceFileName">The file to copy.</param>
    /// <param name="destFileName">The new file.</param>
    /// <param name="overwrite">Whether to replace a file that exists.</param>
    /// <param name="cancellationToken">Stops the copy and removes the unfinished file.</param>
    public async Task CopyAsync(string sourceFileName, string destFileName, bool overwrite = false, CancellationToken cancellationToken = default)
    {
        var source = system.For(sourceFileName);
        var destination = system.For(destFileName);
        if (source is LocalBackend && destination is LocalBackend)
        {
            // It can clone on file systems that support that.
            await Task.Run(() => File.Copy(sourceFileName, destFileName, overwrite), cancellationToken).ConfigureAwait(false);
            return;
        }

        var reading = new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.Read, Options = FileOptions.SequentialScan | FileOptions.Asynchronous };
        await using var input = await source.OpenAsync(sourceFileName, reading, cancellationToken).ConfigureAwait(false);
        // Read while the file is open, so that they belong to the content that is copied.
        var entry = await source.FindAsync(sourceFileName, cancellationToken).ConfigureAwait(false);

        var writing = new FileStreamOptions { Mode = overwrite ? FileMode.Create : FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous };
        var output = await destination.OpenAsync(destFileName, writing, cancellationToken).ConfigureAwait(false);
        try
        {
            await using (output.ConfigureAwait(false))
            {
                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            }

            if (entry is { } original)
            {
                await destination.SetAsync(destFileName, original.Attributes, null, null, original.WrittenAt, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            await destination.DeleteFileAsync(destFileName, CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            throw;
        }
    }

    /// <summary>Moves or renames a file. Within one share this is a single step. Otherwise the file is copied and then deleted.</summary>
    /// <param name="sourceFileName">The file to move.</param>
    /// <param name="destFileName">The new path. It must not exist.</param>
    public void Move(string sourceFileName, string destFileName) => Move(sourceFileName, destFileName, overwrite: false);

    /// <inheritdoc cref="Move(string, string)"/>
    /// <param name="sourceFileName">The file to move.</param>
    /// <param name="destFileName">The new path.</param>
    /// <param name="overwrite">Whether to replace a file that exists.</param>
    public void Move(string sourceFileName, string destFileName, bool overwrite) => Blocking.Run(() => MoveAsync(sourceFileName, destFileName, overwrite));

    /// <inheritdoc cref="Move(string, string)"/>
    /// <param name="sourceFileName">The file to move.</param>
    /// <param name="destFileName">The new path.</param>
    /// <param name="overwrite">Whether to replace a file that exists.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task MoveAsync(string sourceFileName, string destFileName, bool overwrite = false, CancellationToken cancellationToken = default)
    {
        var source = system.For(sourceFileName);
        var isMoved = source == system.For(destFileName)
            && await source.TryMoveFileAsync(sourceFileName, destFileName, overwrite, cancellationToken).ConfigureAwait(false);
        if (!isMoved)
        {
            await CopyAsync(sourceFileName, destFileName, overwrite, cancellationToken).ConfigureAwait(false);
            await source.DeleteFileAsync(sourceFileName, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc cref="File.Delete(string)"/>
    public void Delete(string path) => Blocking.Run(() => DeleteAsync(path));

    /// <inheritdoc cref="File.Delete(string)"/>
    public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => system.For(path).DeleteFileAsync(path, cancellationToken);

    private static DateTimeOffset AsUtc(DateTime time) =>
        time.Kind == DateTimeKind.Local ? time.ToUniversalTime() : DateTime.SpecifyKind(time, DateTimeKind.Utc);

    private SmbEntry GetTimes(string path) => Blocking.Run(() => system.For(path).FindAsync(path, default)) ?? new("", 0, 0, NoTime, NoTime, NoTime);

    private void SetTimes(string path, DateTimeOffset? createdAt, DateTimeOffset? accessedAt, DateTimeOffset? writtenAt) =>
        Blocking.Run(() => system.For(path).SetAsync(path, null, createdAt, accessedAt, writtenAt, default));

    private async Task<SmbEntry> GetEntryAsync(string path, CancellationToken cancellationToken)
    {
        if (await system.For(path).FindAsync(path, cancellationToken).ConfigureAwait(false) is { } entry)
        {
            return entry;
        }

        var parent = DomainPath.GetDirectoryName(path);
        throw string.IsNullOrEmpty(parent) || await system.For(parent).FindAsync(parent, cancellationToken).ConfigureAwait(false) is not null
            ? new FileNotFoundException($"Could not find file '{path}'.", path)
            : new DirectoryNotFoundException($"Could not find a part of the path '{path}'.");
    }

    private async Task<StreamReader> OpenReaderAsync(string path, Encoding encoding, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        return new(await OpenReadAsync(path, cancellationToken).ConfigureAwait(false), encoding, detectEncodingFromByteOrderMarks: true);
    }

    private async Task<StreamWriter> OpenWriterAsync(string path, FileMode mode, Encoding? encoding, CancellationToken cancellationToken)
    {
        var stream = await OpenAsync(path, mode, FileAccess.Write, FileShare.Read, cancellationToken).ConfigureAwait(false);
        // The default of StreamWriter is UTF-8 without a byte order mark, as in System.IO.
        return encoding is null ? new(stream) : new(stream, encoding);
    }

    private async Task WriteAsync(string path, FileMode mode, byte[] bytes, CancellationToken cancellationToken)
    {
        await using var stream = await OpenAsync(path, mode, FileAccess.Write, FileShare.Read, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task WriteTextAsync(string path, FileMode mode, string? contents, Encoding? encoding, CancellationToken cancellationToken)
    {
        await using var writer = await OpenWriterAsync(path, mode, encoding, cancellationToken).ConfigureAwait(false);
        await writer.WriteAsync(contents.AsMemory(), cancellationToken).ConfigureAwait(false);
        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task WriteLinesAsync(string path, FileMode mode, IEnumerable<string> contents, Encoding? encoding, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contents);
        await using var writer = await OpenWriterAsync(path, mode, encoding, cancellationToken).ConfigureAwait(false);
        foreach (var line in contents)
        {
            await writer.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}
