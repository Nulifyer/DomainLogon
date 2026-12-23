using Microsoft.Extensions.Logging;

namespace DomainLogon;

/// <summary>Optional settings for a <see cref="KerberosContext"/>.</summary>
public sealed class KerberosOptions
{
    /// <summary>
    /// Domain controllers to use, as <c>host</c> or <c>host:port</c>. When empty, they are found through DNS, as Windows does.
    /// </summary>
    public IReadOnlyList<string> DomainControllers { get; set; } = [];

    /// <summary>
    /// Asks for tickets that live this long. The domain can grant less. When null, the domain decides, which is normally 10 hours.
    /// </summary>
    public TimeSpan? TicketLifetime { get; set; }

    /// <summary>Allows RC4, which is broken and off in current domains. Use it only for an account that has no AES keys.</summary>
    public bool AllowRc4 { get; set; }

    /// <summary>
    /// Opens local files as the running process instead of this account. It matters only on Windows: elsewhere a domain account
    /// does not exist for the local disk, so local files are always opened as the process.
    /// </summary>
    public bool LocalFilesAsProcess { get; set; }

    /// <summary>
    /// The most data that one open file on a share holds in its buffers, in bytes. They take up to a third more memory. Buffers start
    /// small and grow only when the network needs it, so a larger limit helps with fast connections to distant servers. The least is 256 KiB.
    /// </summary>
    public int MaxFileBufferSize { get; set; } = 16 * 1024 * 1024;

    /// <summary>
    /// The most data that all open files on shares hold in their buffers together, in bytes. Each file always gets 256 KiB, so many open
    /// files can exceed it. When null, it is an eighth of the memory that .NET may use, which in a container follows the container's limit.
    /// </summary>
    public long? MaxTotalFileBufferSize { get; set; }

    /// <summary>Receives sign-in and ticket logs. Passwords, keys and tickets are never logged by this package.</summary>
    public ILoggerFactory? LoggerFactory { get; set; }
}
