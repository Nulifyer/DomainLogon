using System.IO.Enumeration;
using System.Runtime.CompilerServices;
using DomainLogon.Files.Protocol;

namespace DomainLogon.Files.Backends;

/// <summary>Works on shares through the SMB client.</summary>
internal sealed class ShareBackend(SmbClient client) : IFileBackend
{
    private const FileShare ShareAll = FileShare.ReadWrite | FileShare.Delete;

    public async Task<Stream> OpenAsync(string path, FileStreamOptions options, CancellationToken cancellationToken)
    {
        var location = DomainPath.Parse(path);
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
        return new SmbFileStream(file, options, client.Budget);
    }

    public async Task<SmbEntry?> FindAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var file = await OpenForAsync(DomainPath.Parse(path), SmbAccess.ReadAttributes, SmbCreateOptions.None, cancellationToken).ConfigureAwait(false);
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
        await using var file = await OpenForAsync(DomainPath.Parse(path), SmbAccess.WriteAttributes, SmbCreateOptions.None, cancellationToken).ConfigureAwait(false);
        await file.SetBasicAsync(attributes, createdAt, accessedAt, writtenAt, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteFileAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            await using var file = await OpenForAsync(
                DomainPath.Parse(path),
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
        DeleteDirectoryAsync(DomainPath.Parse(path), recursive, expected: null, cancellationToken);

    public async Task CreateDirectoryAsync(string path, CancellationToken cancellationToken)
    {
        var location = DomainPath.Parse(path);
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
        if (!DomainPath.IsSharePath(destination))
        {
            return false;
        }

        try
        {
            await using var file = await OpenForAsync(DomainPath.Parse(source), SmbAccess.Delete, SmbCreateOptions.NonDirectory | SmbCreateOptions.OpenReparsePoint, cancellationToken).ConfigureAwait(false);
            return await TryRenameAsync(file, DomainPath.Parse(destination), overwrite, cancellationToken).ConfigureAwait(false);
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
    }

    public async Task MoveDirectoryAsync(string source, string destination, CancellationToken cancellationToken)
    {
        await using var directory = await OpenDirectoryAsync(DomainPath.Parse(source), SmbAccess.Delete, SmbCreateOptions.OpenReparsePoint, cancellationToken).ConfigureAwait(false);
        if (!await TryRenameAsync(directory, DomainPath.Parse(destination), overwrite: false, cancellationToken).ConfigureAwait(false))
        {
            throw SmbError.Create(NtStatus.NotSameDevice, destination);
        }
    }

    public async IAsyncEnumerable<(string Path, SmbEntry Entry)> EnumerateAsync(string path, string pattern, EnumerationOptions options, EntryKinds kinds, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Like System.IO, "sub\*.txt" searches the folder "sub".
        var nameStart = pattern.LastIndexOfAny(['\\', '/']) + 1;
        if (nameStart > 0)
        {
            path = DomainPath.Combine(path, pattern[..(nameStart - 1)]);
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
                directory = await OpenDirectoryAsync(DomainPath.Parse(folder.Path), SmbAccess.ReadData | SmbAccess.ReadAttributes, SmbCreateOptions.None, cancellationToken).ConfigureAwait(false);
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

                        var fullPath = DomainPath.Combine(folder.Path, entry.Name);
                        // A link can point to its own parent, so links are listed but not followed. DFS links are what a namespace is made of.
                        var isFollowed = entry.IsDfsLink || !entry.Attributes.HasFlag(FileAttributes.ReparsePoint);
                        if (entry.IsDirectory && options.RecurseSubdirectories && folder.Depth < options.MaxRecursionDepth && isFollowed)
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

    private async Task<bool> TryRenameAsync(SmbOpenFile file, SmbLocation destination, bool overwrite, CancellationToken cancellationToken)
    {
        // Without DFS, a path says itself which share it is on. With DFS, two paths of one namespace can be on different servers.
        var mayUseDfs = file.Tree.IsDfs || !file.Location.IsSameShare(destination);
        var target = mayUseDfs ? await client.ResolveAsync(destination, cancellationToken).ConfigureAwait(false) : destination;
        if (!file.Location.IsSameShare(target))
        {
            return false;
        }

        await file.RenameAsync(target, overwrite, cancellationToken).ConfigureAwait(false);
        return true;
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

    private async Task DeleteDirectoryAsync(SmbLocation location, bool recursive, SmbLocation? expected, CancellationToken cancellationToken)
    {
        await using var directory = await OpenDirectoryAsync(location, SmbAccess.Delete | SmbAccess.ReadData | SmbAccess.ReadAttributes, SmbCreateOptions.OpenReparsePoint, cancellationToken).ConfigureAwait(false);

        if (expected is not null && directory.Location != expected)
        {
            throw HoldsDfsLink(location);
        }

        // A link to a folder is removed without touching the folder.
        if (recursive && !directory.Entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            for (var isFirst = true; await directory.ListAsync("*", isFirst, cancellationToken).ConfigureAwait(false) is { } entries; isFirst = false)
            {
                foreach (var entry in entries)
                {
                    var child = location.Append(entry.Name);
                    if (entry.IsDfsLink)
                    {
                        throw HoldsDfsLink(child);
                    }

                    if (entry.IsDirectory)
                    {
                        await DeleteDirectoryAsync(child, recursive: true, directory.Location.Append(entry.Name), cancellationToken).ConfigureAwait(false);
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

    // Nobody who deletes a folder expects to empty the share behind a link in it.
    private static IOException HoldsDfsLink(SmbLocation link) =>
        new($"'{link}' is a DFS link. Remove it with the DFS tools before deleting the folder that holds it.");
}
