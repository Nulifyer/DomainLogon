namespace Nulifyer.Kerberos.Smb.Protocol;

/// <summary>Turns server status codes into the exceptions that System.IO throws for the same problem.</summary>
internal static class SmbError
{
    public const int NotADirectoryResult = unchecked((int)0x80070000) | 267;

    /// <summary>True for a path that cannot exist: a name with forbidden characters, or an unknown share.</summary>
    public static bool IsBadName(Exception e) =>
        e is IOException && (e.HResult == (unchecked((int)0x80070000) | 123) || e.HResult == (unchecked((int)0x80070000) | 67));

    public static void ThrowIfFailed(NtStatus status, string path)
    {
        // The two highest bits are the severity. Warnings, such as a partial result, are for the caller to judge.
        if ((uint)status >= 0xC0000000)
        {
            throw Create(status, path);
        }
    }

    public static Exception Create(NtStatus status, string path) => status switch
    {
        NtStatus.ObjectNameNotFound or NtStatus.NoSuchFile =>
            new FileNotFoundException($"Could not find file '{path}'.", path),
        NtStatus.ObjectPathNotFound =>
            new DirectoryNotFoundException($"Could not find a part of the path '{path}'."),
        NtStatus.AccessDenied or NtStatus.PrivilegeNotHeld or NtStatus.FileIsADirectory or NtStatus.DeletePending or NtStatus.CannotDelete =>
            new UnauthorizedAccessException($"Access to the path '{path}' is denied."),
        NtStatus.NameTooLong =>
            new PathTooLongException($"The path '{path}' is too long."),
        NtStatus.SharingViolation => Io(32, $"The process cannot access the file '{path}' because it is being used by another process."),
        NtStatus.FileLockConflict => Io(33, $"The process cannot access the file '{path}' because another process has locked a portion of the file."),
        NtStatus.ObjectNameCollision => Io(80, $"The file '{path}' already exists."),
        NtStatus.BadNetworkName => Io(67, $"The share in the path '{path}' does not exist."),
        NtStatus.DiskFull => Io(112, $"There is not enough space on the disk. : '{path}'"),
        NtStatus.ObjectNameInvalid or NtStatus.ObjectPathSyntaxBad => Io(123, $"The filename, directory name, or volume label syntax is incorrect. : '{path}'"),
        NtStatus.NotSameDevice => Io(17, $"The source and destination are not on the same share. : '{path}'"),
        NtStatus.DirectoryNotEmpty => Io(145, $"The directory is not empty. : '{path}'"),
        NtStatus.NotADirectory => Io(267, $"The directory name is invalid. : '{path}'"),
        NtStatus.PathNotCovered => new SmbPathNotCoveredException(path),
        // FACILITY_NT_BIT, as Windows does for a status that has no Win32 code.
        _ => new IOException($"The file server returned {status} (0x{(uint)status:X8}). : '{path}'") { HResult = (int)((uint)status | 0x10000000) }
    };

    // HRESULT_FROM_WIN32
    private static IOException Io(int win32, string message) => new(message, unchecked((int)0x80070000) | win32);
}

/// <summary>The path leads through a DFS link, so another share has it.</summary>
internal sealed class SmbPathNotCoveredException(string path) : IOException($"The DFS link in '{path}' could not be followed.");
