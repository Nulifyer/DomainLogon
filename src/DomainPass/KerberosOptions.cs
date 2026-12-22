using Microsoft.Extensions.Logging;

namespace DomainPass;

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

    /// <summary>Receives sign-in and ticket logs. Passwords, keys and tickets are never logged by this package.</summary>
    public ILoggerFactory? LoggerFactory { get; set; }
}
