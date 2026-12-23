using System.Diagnostics.CodeAnalysis;
using DomainLogon.Files.Protocol;

namespace DomainLogon.Files;

/// <summary>
/// Path operations that work for share paths on every platform. On Linux, <see cref="Path"/> does not treat <c>\</c> as a separator.
/// Both <c>\\server\share</c> and <c>//server/share</c> are share paths. Other paths are handed to <see cref="Path"/>.
/// </summary>
public static class DomainPath
{
    private static readonly char[] Separators = ['\\', '/'];

    /// <summary>True when the path starts with two separators, as in <c>\\server\share</c>.</summary>
    /// <param name="path">The path to check.</param>
    public static bool IsSharePath([NotNullWhen(true)] string? path) =>
        path is { Length: > 2 } && IsSeparator(path[0]) && IsSeparator(path[1])
        // \\?\C:\ and \\.\C:\ are Windows' long forms of local paths.
        && path[2] is not ('?' or '.');

    /// <summary>Joins paths, like <see cref="Path.Combine(string[])"/>. A later part that is a full path replaces the earlier ones.</summary>
    /// <param name="paths">The parts to join.</param>
    public static string Combine(params ReadOnlySpan<string> paths)
    {
        var result = "";
        foreach (var part in paths)
        {
            ArgumentNullException.ThrowIfNull(part, nameof(paths));
            if (part.Length == 0)
            {
                continue;
            }

            if (result.Length == 0 || IsSharePath(part))
            {
                result = part;
            }
            else if (!IsSharePath(result))
            {
                result = Path.Combine(result, part);
            }
            else if (IsSeparator(part[0]))
            {
                // Windows would drop the server and share here, which is never what a share path means.
                throw new ArgumentException($"'{part}' starts with a separator, so it cannot follow '{result}'.", nameof(paths));
            }
            else
            {
                result = IsSeparator(result[^1]) ? result + part : result + '\\' + part;
            }
        }

        return result;
    }

    /// <summary>Returns the last part of the path, or an empty string when the path ends with a separator.</summary>
    /// <param name="path">The path to read.</param>
    [return: NotNullIfNotNull(nameof(path))]
    public static string? GetFileName(string? path) =>
        IsSharePath(path) ? path[(path.LastIndexOfAny(Separators) + 1)..] : Path.GetFileName(path);

    /// <summary>Returns the last part of the path without its extension.</summary>
    /// <param name="path">The path to read.</param>
    [return: NotNullIfNotNull(nameof(path))]
    public static string? GetFileNameWithoutExtension(string? path) => Path.GetFileNameWithoutExtension(GetFileName(path));

    /// <summary>Returns the extension with its dot, or an empty string.</summary>
    /// <param name="path">The path to read.</param>
    [return: NotNullIfNotNull(nameof(path))]
    public static string? GetExtension(string? path) => Path.GetExtension(GetFileName(path));

    /// <summary>Replaces the extension, or removes it when the new one is null.</summary>
    /// <param name="path">The path to change.</param>
    /// <param name="extension">The new extension, with or without its dot.</param>
    [return: NotNullIfNotNull(nameof(path))]
    public static string? ChangeExtension(string? path, string? extension)
    {
        if (!IsSharePath(path))
        {
            return Path.ChangeExtension(path, extension);
        }

        var name = GetFileName(path);
        return path[..^name.Length] + Path.ChangeExtension(name, extension);
    }

    /// <summary>Returns the folder that holds the path, or null when the path is the share itself.</summary>
    /// <param name="path">The path to read.</param>
    public static string? GetDirectoryName(string? path)
    {
        if (!IsSharePath(path))
        {
            return Path.GetDirectoryName(path);
        }

        var root = GetPathRoot(path)!;
        var end = path.LastIndexOfAny(Separators);
        while (end > root.Length && IsSeparator(path[end - 1]))
        {
            end--;
        }

        return end < root.Length ? (path.Length > root.Length ? root : null) : path[..end];
    }

    /// <summary>Returns <c>\\server\share</c> of a share path.</summary>
    /// <param name="path">The path to read.</param>
    public static string? GetPathRoot(string? path)
    {
        if (!IsSharePath(path))
        {
            return Path.GetPathRoot(path);
        }

        var share = path.IndexOfAny(Separators, 2);
        var end = share < 0 ? -1 : path.IndexOfAny(Separators, share + 1);
        return end < 0 ? path : path[..end];
    }

    internal static bool IsSeparator(char value) => value is '\\' or '/';

    /// <summary>Splits a share path into server, share and the rest. Resolves <c>.</c> and <c>..</c>, which servers do not accept.</summary>
    internal static SmbLocation Parse(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (path.Contains('\0'))
        {
            throw new ArgumentException("The path contains a null character.", nameof(path));
        }

        // Windows' long form of a share path.
        const string LongPrefix = @"\\?\UNC\";
        var rest = path.StartsWith(LongPrefix, StringComparison.OrdinalIgnoreCase) ? path[LongPrefix.Length..] : path;
        var parts = rest.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[0] is "?" or "." || parts[1] is "." or "..")
        {
            throw new ArgumentException($@"'{path}' does not name a share. Write it as \\server\share\folder\file.", nameof(path));
        }

        var kept = new List<string>(parts.Length);
        foreach (var part in parts.AsSpan(2))
        {
            if (part == "..")
            {
                if (kept.Count > 0)
                {
                    kept.RemoveAt(kept.Count - 1);
                }
            }
            else if (part.TrimEnd('.', ' ') is { Length: > 0 } name)
            {
                // Windows drops dots and spaces at the end of a name. A file stored with them could not be opened there.
                kept.Add(name);
            }
        }

        return new(parts[0], parts[1], string.Join('\\', kept));
    }
}
