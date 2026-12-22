using System.IO.Enumeration;
using System.Runtime.CompilerServices;
using Nulifyer.Kerberos.Smb.Protocol;

namespace Nulifyer.Kerberos.Smb.Files;

/// <summary>Works on shares through the SMB client.</summary>
internal sealed class ShareBackend(SmbClient client) : IFileBackend
{
    private const FileShare ShareAll = FileShare.ReadWrite | FileShare.Delete;

    public async Task<Stream> OpenAsync(string path, FileStreamOptions options, CancellationToken cancellationToken)
    {
        var location = SmbPath.Parse(path);
        var file = await client.OpenAsync(
            location,
            ToAccess(options),
            options.Share,
            options.Mode switch
            {
                FileMode.CreateNew => SmbDisposition.Create,
                FileMode.Create => SmbDisposition.OverwriteOrCreate,
                FileMode.Open => SmbDisposition.Open,
                FileMode.Truncate => SmbDisposition.Overwrite,
                _ => SmbDisposition.OpenOrCreate
            },
            ToCreateOptions(options.Options),
            FileAttributes.Normal,
            cancellationToken).ConfigureAwait(false);
        return new SmbFileStream(file, options);
    }

    public async Task<SmbEntry?> FindAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var file = await OpenForAsync(SmbPath.Parse(path), SmbAccess.ReadAttributes, SmbCreateOptions.None, cancellationToken).ConfigureAwait(false);
            await file.DisposeAsync().ConfigureAwait(false);
            return file.Entry;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or PathTooLongException || SmbError.IsBadName(e))
        {
            return null;
        }
    }

    public async Task SetAsync(string path, FileAttributes? attributes, DateTimeOffset? createdAt, DateTimeOffset? accessedAt, DateTimeOffset? writtenAt, CancellationToken cancellationToken)
    {
        await using var file = await OpenForAsync(SmbPath.Parse(path), SmbAccess.WriteAttributes, SmbCreateOptions.None, cancellationToken).ConfigureAwait(false);
        await file.SetBasicAsync(attributes, createdAt, accessedAt, writtenAt, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteFileAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            await using var file = await OpenForAsync(
                SmbPath.Parse(path),
                SmbAccess.Delete,
                SmbCreateOptions.NonDirectory | SmbCreateOptions.OpenReparsePoint | SmbCreateOptions.DeleteOnClose,
                cancellationToken).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            // Like File.Delete: the file is gone, which is what the caller wanted.
        }
    }

    public Task DeleteDirectoryAsync(string path, bool recursive, CancellationToken cancellationToken) =>
        DeleteDirectoryAsync(SmbPath.Parse(path), recursive, cancellationToken);

    public async Task CreateDirectoryAsync(string path, CancellationToken cancellationToken)
    {
        var location = SmbPath.Parse(path);
        try
        {
            await CreateOneAsync(location, cancellationToken).ConfigureAwait(false);
        }
        catch (DirectoryNotFoundException) when (location.Path.Contains('\\'))
        {
            // The parents are missing. This is the rare case, so they are only made after the direct way failed.
            var names = location.Path.Split('\\');
            for (var count = 1; count <= names.Length; count++)
            {
                await CreateOneAsync(location with { Path = string.Join('\\', names[..count]) }, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public async Task<bool> TryMoveFileAsync(string source, string destination, bool overwrite, CancellationToken cancellationToken)
    {
        if (!TryGetSameShare(source, destination, out var from, out var to))
        {
            return false;
        }

        try
        {
            await using var file = await OpenForAsync(from, SmbAccess.Delete, SmbCreateOptions.NonDirectory | SmbCreateOptions.OpenReparsePoint, cancellationToken).ConfigureAwait(false);
            await file.RenameAsync(to, overwrite, cancellationToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException)
        {
            if (await FindAsync(source, cancellationToken).ConfigureAwait(false) is { IsDirectory: true })
            {
                // File.Move does not see directories.
                throw new FileNotFoundException($"Could not find file '{source}'.", source);
            }

            throw;
        }

        return true;
    }

    public async Task MoveDirectoryAsync(string source, string destination, CancellationToken cancellationToken)
    {
        if (!TryGetSameShare(source, destination, out var from, out var to))
        {
            throw SmbError.Create(NtStatus.NotSameDevice, destination);
        }

        await using var directory = await OpenDirectoryAsync(from, SmbAccess.Delete, SmbCreateOptions.OpenReparsePoint, cancellationToken).ConfigureAwait(false);
        await directory.RenameAsync(to, overwrite: false, cancellationToken).ConfigureAwait(false);
    }

    public async IAsyncEnumerable<(string Path, SmbEntry Entry)> EnumerateAsync(string path, string pattern, EnumerationOptions options, EntryKinds kinds, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Like System.IO, "sub\*.txt" searches the folder "sub".
        var nameStart = pattern.LastIndexOfAny(['\\', '/']) + 1;
        if (nameStart > 0)
        {
            path = SmbPath.Combine(path, pattern[..(nameStart - 1)]);
            pattern = pattern[nameStart..];
        }

        var matches = CreateMatcher(pattern, options);
        var serverPattern = GetServerPattern(pattern, options);
        var folders = new Queue<(string Path, int Depth)>([(path, 0)]);
        while (folders.TryDequeue(out var folder))
        {
            SmbOpenFile directory;
            try
            {
                directory = await OpenDirectoryAsync(SmbPath.Parse(folder.Path), SmbAccess.ReadData | SmbAccess.ReadAttributes, SmbCreateOptions.None, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (folder.Depth > 0 && (e is DirectoryNotFoundException || (e is UnauthorizedAccessException && options.IgnoreInaccessible)))
            {
                // Deleted since it was listed, or closed to this account.
                continue;
            }

            await using (directory.ConfigureAwait(false))
            {
                for (var isFirst = true; await directory.ListAsync(serverPattern, isFirst, cancellationToken).ConfigureAwait(false) is { } entries; isFirst = false)
                {
                    foreach (var entry in entries)
                    {
                        if ((entry.Attributes & options.AttributesToSkip) != 0)
                        {
                            continue;
                        }

                        var fullPath = SmbPath.Combine(folder.Path, entry.Name);
                        // A link can point to its own parent, so links are listed but not followed.
                        if (entry.IsDirectory && options.RecurseSubdirectories && folder.Depth < options.MaxRecursionDepth && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        {
                            folders.Enqueue((fullPath, folder.Depth + 1));
                        }

                        if (kinds.HasFlag(entry.IsDirectory ? EntryKinds.Directories : EntryKinds.Files) && matches(entry.Name))
                        {
                            yield return (fullPath, entry);
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Lets the server filter where every server agrees with .NET or returns more: a fixed text with one <c>*</c> at either end.
    /// The client checks the names again in all cases.
    /// </summary>
    internal static string GetServerPattern(string pattern, EnumerationOptions options)
    {
        var text = pattern.AsSpan().Trim('*');
        var isSimple = pattern.Length - text.Length <= 1 && text.Length > 1 && !text.ContainsAny("*?<>\"") && text[^1] != '.';
        return isSimple && !options.RecurseSubdirectories ? pattern : "*";
    }

    private static Func<string, bool> CreateMatcher(string pattern, EnumerationOptions options)
    {
        // File servers ignore case, and so does Windows. That also holds for a client on Linux.
        var ignoreCase = options.MatchCasing != MatchCasing.CaseSensitive;
        if (options.MatchType == MatchType.Simple)
        {
            return name => FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase);
        }

        // System.IO gives these two the meaning "everything".
        var translated = FileSystemName.TranslateWin32Expression(pattern is "" or "*.*" ? "*" : pattern);
        return name => FileSystemName.MatchesWin32Expression(translated, name, ignoreCase);
    }

    private static bool TryGetSameShare(string source, string destination, out SmbLocation from, out SmbLocation to)
    {
        from = SmbPath.Parse(source);
        to = SmbPath.IsSharePath(destination) ? SmbPath.Parse(destination) : default;
        return string.Equals(from.Server, to.Server, StringComparison.OrdinalIgnoreCase) && string.Equals(from.Share, to.Share, StringComparison.OrdinalIgnoreCase);
    }

    private static SmbAccess ToAccess(FileStreamOptions options)
    {
        var access = SmbAccess.ReadAttributes | SmbAccess.Synchronize;
        if (options.Access.HasFlag(FileAccess.Read))
        {
            access |= SmbAccess.GenericRead;
        }

        if (options.Access.HasFlag(FileAccess.Write))
        {
            access |= SmbAccess.GenericWrite;
        }

        return options.Options.HasFlag(FileOptions.DeleteOnClose) ? access | SmbAccess.Delete : access;
    }

    private static SmbCreateOptions ToCreateOptions(FileOptions options)
    {
        var result = SmbCreateOptions.NonDirectory;
        result |= options.HasFlag(FileOptions.WriteThrough) ? SmbCreateOptions.WriteThrough : 0;
        result |= options.HasFlag(FileOptions.SequentialScan) ? SmbCreateOptions.SequentialOnly : 0;
        result |= options.HasFlag(FileOptions.RandomAccess) ? SmbCreateOptions.RandomAccess : 0;
        result |= options.HasFlag(FileOptions.DeleteOnClose) ? SmbCreateOptions.DeleteOnClose : 0;
        return result;
    }

    private Task<SmbOpenFile> OpenForAsync(SmbLocation location, SmbAccess access, SmbCreateOptions options, CancellationToken cancellationToken) =>
        client.OpenAsync(location, access, ShareAll, SmbDisposition.Open, options, 0, cancellationToken);

    private async Task<SmbOpenFile> OpenDirectoryAsync(SmbLocation location, SmbAccess access, SmbCreateOptions options, CancellationToken cancellationToken)
    {
        try
        {
            return await OpenForAsync(location, access, options | SmbCreateOptions.Directory, cancellationToken).ConfigureAwait(false);
        }
        catch (FileNotFoundException e)
        {
            throw new DirectoryNotFoundException($"Could not find a part of the path '{location}'.", e);
        }
    }

    private async Task CreateOneAsync(SmbLocation location, CancellationToken cancellationToken)
    {
        // The share itself always exists. Opening it checks that it does.
        var disposition = location.Path.Length == 0 ? SmbDisposition.Open : SmbDisposition.OpenOrCreate;
        try
        {
            await using var directory = await client.OpenAsync(location, SmbAccess.ReadAttributes, ShareAll, disposition, SmbCreateOptions.Directory, FileAttributes.Directory, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException e) when (e.HResult == SmbError.NotADirectoryResult)
        {
            throw SmbError.Create(NtStatus.ObjectNameCollision, location.ToString());
        }
    }

    private async Task DeleteDirectoryAsync(SmbLocation location, bool recursive, CancellationToken cancellationToken)
    {
        await using var directory = await OpenDirectoryAsync(location, SmbAccess.Delete | SmbAccess.ReadData | SmbAccess.ReadAttributes, SmbCreateOptions.OpenReparsePoint, cancellationToken).ConfigureAwait(false);

        // A link to a folder is removed without touching the folder.
        if (recursive && !directory.Entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            for (var isFirst = true; await directory.ListAsync("*", isFirst, cancellationToken).ConfigureAwait(false) is { } entries; isFirst = false)
            {
                foreach (var entry in entries)
                {
                    var child = location with { Path = location.Path.Length == 0 ? entry.Name : $@"{location.Path}\{entry.Name}" };
                    if (entry.IsDirectory)
                    {
                        await DeleteDirectoryAsync(child, recursive: true, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await DeleteFileAsync(child.ToString(), cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }

        await directory.DeleteAsync(cancellationToken).ConfigureAwait(false);
    }
}
