using DomainLogon.Files.Backends;
using DomainLogon.Files.Protocol;

namespace DomainLogon.Files;

/// <summary>
/// What <see cref="DomainFileInfo"/> and <see cref="DomainDirectoryInfo"/> share. Like <see cref="FileSystemInfo"/>, it asks the server once and
/// then keeps the answer until <see cref="Refresh"/>. Items from a listing already have it.
/// </summary>
public abstract class DomainFileSystemInfo
{
    private static readonly SmbEntry Missing = new("", (FileAttributes)(-1), 0, DateTimeOffset.FromFileTime(0), DateTimeOffset.FromFileTime(0), DateTimeOffset.FromFileTime(0));
    private SmbEntry? entry;

    private protected DomainFileSystemInfo(DomainFileSystem system, string path, SmbEntry? entry)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        FileSystem = system;
        FullName = DomainPath.IsSharePath(path) ? DomainPath.Parse(path).ToString() : Path.GetFullPath(path);
        this.entry = entry;
    }

    /// <summary>The whole path.</summary>
    public string FullName { get; private set; }

    /// <summary>The last part of the path.</summary>
    public string Name => DomainPath.GetFileName(FullName);

    /// <summary>The extension with its dot, or an empty string.</summary>
    public string Extension => DomainPath.GetExtension(FullName);

    /// <summary>Whether it exists and is of this kind.</summary>
    public abstract bool Exists { get; }

    /// <summary>The attributes, or -1 when it does not exist.</summary>
    public FileAttributes Attributes
    {
        get => Entry.Attributes;
        set => Change(value, null, null, null);
    }

    /// <summary>When it was created, in local time.</summary>
    public DateTime CreationTime
    {
        get => Entry.CreatedAt.LocalDateTime;
        set => Change(null, value.ToUniversalTime(), null, null);
    }

    /// <summary>When it was created, in UTC.</summary>
    public DateTime CreationTimeUtc
    {
        get => Entry.CreatedAt.UtcDateTime;
        set => Change(null, DateTime.SpecifyKind(value, DateTimeKind.Utc), null, null);
    }

    /// <summary>When it was last read, in local time. Many servers do not keep this up to date.</summary>
    public DateTime LastAccessTime
    {
        get => Entry.AccessedAt.LocalDateTime;
        set => Change(null, null, value.ToUniversalTime(), null);
    }

    /// <summary>When it was last read, in UTC. Many servers do not keep this up to date.</summary>
    public DateTime LastAccessTimeUtc
    {
        get => Entry.AccessedAt.UtcDateTime;
        set => Change(null, null, DateTime.SpecifyKind(value, DateTimeKind.Utc), null);
    }

    /// <summary>When it was last changed, in local time.</summary>
    public DateTime LastWriteTime
    {
        get => Entry.WrittenAt.LocalDateTime;
        set => Change(null, null, null, value.ToUniversalTime());
    }

    /// <summary>When it was last changed, in UTC.</summary>
    public DateTime LastWriteTimeUtc
    {
        get => Entry.WrittenAt.UtcDateTime;
        set => Change(null, null, null, DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }

    internal SmbEntry Entry
    {
        get
        {
            if (entry is null)
            {
                Refresh();
            }

            return entry!.Value;
        }
    }

    private protected DomainFileSystem FileSystem { get; }

    private protected bool IsFound => Entry.Attributes != Missing.Attributes;

    /// <summary>Asks the server again.</summary>
    public void Refresh() => Blocking.Run(() => RefreshAsync());

    /// <summary>Asks the server again. After this, the properties need no request, so asynchronous callers do not block.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    public async Task RefreshAsync(CancellationToken cancellationToken = default) =>
        entry = await FileSystem.For(FullName).FindAsync(FullName, cancellationToken).ConfigureAwait(false) ?? Missing;

    /// <summary>Returns the path.</summary>
    public override string ToString() => FullName;

    private protected void Forget() => entry = null;

    private protected void SetPath(string path)
    {
        FullName = DomainPath.IsSharePath(path) ? DomainPath.Parse(path).ToString() : Path.GetFullPath(path);
        entry = null;
    }

    private void Change(FileAttributes? attributes, DateTimeOffset? createdAt, DateTimeOffset? accessedAt, DateTimeOffset? writtenAt)
    {
        Blocking.Run(() => FileSystem.For(FullName).SetAsync(FullName, attributes, createdAt, accessedAt, writtenAt, CancellationToken.None));
        entry = null;
    }
}
