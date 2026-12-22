using System.Net;

namespace Nulifyer.Kerberos.Smb.Protocol;

/// <summary>What the client offers a server. The tests narrow it to reach every variant.</summary>
internal sealed record SmbConnectionOptions
{
    public static SmbConnectionOptions Default { get; } = new();

    public IReadOnlyList<SmbDialect> Dialects { get; init; } = [SmbDialect.Smb300, SmbDialect.Smb302, SmbDialect.Smb311];

    // In order of preference. GCM comes first because it is several times faster.
    public IReadOnlyList<SmbCipher> Ciphers { get; init; } = [SmbCipher.Aes128Gcm, SmbCipher.Aes256Gcm, SmbCipher.Aes128Ccm, SmbCipher.Aes256Ccm];

    /// <summary>Connects here instead of asking DNS for the server. The tests put a relay in between with it.</summary>
    public IPEndPoint? Relay { get; init; }

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How long a server can stay silent about one request before the connection counts as lost.</summary>
    public TimeSpan ResponseTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(60);
}
