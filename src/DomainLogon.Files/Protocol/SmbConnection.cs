using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace DomainLogon.Files.Protocol;

/// <summary>
/// One TCP connection to a server, with one signed-in session that all callers share. Requests run in parallel.
/// When the ticket runs out, the connection signs in again without disturbing open files.
/// </summary>
internal sealed class SmbConnection : IAsyncDisposable
{
    // Larger than any response the client asks for, which is 8 MiB plus headers.
    private const int MaxPacket = 16 * 1024 * 1024;
    private const int Port = 445;
    private const int CreditTarget = 512;
    private static readonly byte[] NoFile = [.. Enumerable.Repeat((byte)0xFF, 16)];

    private readonly KerberosContext context;
    private readonly SmbConnectionOptions options;
    private readonly Socket socket;
    private readonly NetworkStream stream;
    private readonly SmbCreditWindow credits = new();
    private readonly ConcurrentDictionary<ulong, SmbSentRequest> pending = new();
    private readonly BlockingCollection<(SmbRequest? Request, SmbSentRequest Entry)> outgoing = [];
    private readonly Lock renewal = new();
    private readonly Dictionary<string, Task<SmbTree>> trees = new(StringComparer.OrdinalIgnoreCase);
    private readonly Guid clientId = Guid.NewGuid();

    private SmbSessionKeys? keys;
    private ulong sessionId;
    private bool encryptsSession;
    private SmbCapabilities offeredCapabilities;
    private SmbCapabilities serverCapabilities;
    private Guid serverId;
    private ushort serverSecurityMode;
    private byte[] handshakeHash = new byte[SHA512.HashSizeInBytes];
    private int signInCount;
    private Task<bool>? renewing;
    private DateTimeOffset renewAt;
    private DateTimeOffset expiresAt;
    private volatile Exception? closed;
    private int openFiles;
    private long lastUsed = Environment.TickCount64;

    private SmbConnection(string server, KerberosContext context, SmbConnectionOptions options, Socket socket)
    {
        Server = server;
        this.context = context;
        this.options = options;
        this.socket = socket;
        stream = new NetworkStream(socket, ownsSocket: true);
    }

    public string Server { get; }

    public SmbDialect Dialect { get; private set; }

    public SmbCipher Cipher { get; private set; }

    public int MaxRead { get; private set; }

    public int MaxWrite { get; private set; }

    public int MaxTransact { get; private set; }

    /// <summary>How fast the server answers requests for data.</summary>
    public LowestLatency ReadLatency { get; } = new();

    /// <summary>How fast the server accepts data.</summary>
    public LowestLatency WriteLatency { get; } = new();

    /// <summary>How many times this connection has signed in. More than 1 means that a ticket was replaced.</summary>
    public int SignInCount => signInCount;

    public bool IsClosed => closed is not null;

    public bool IsIdle => Volatile.Read(ref openFiles) == 0 && pending.IsEmpty
        && Environment.TickCount64 - Volatile.Read(ref lastUsed) > options.IdleTimeout.TotalMilliseconds;

    public static async Task<SmbConnection> OpenAsync(string server, KerberosContext context, SmbConnectionOptions options, CancellationToken cancellationToken)
    {
        var socket = await ConnectAsync(server, context, options, cancellationToken).ConfigureAwait(false);
        var connection = new SmbConnection(server, context, options, socket);
        try
        {
            new Thread(connection.Receive) { IsBackground = true, Name = $"SMB from {server}" }.Start();
            new Thread(connection.Send) { IsBackground = true, Name = $"SMB to {server}" }.Start();
            await connection.NegotiateAsync(cancellationToken).ConfigureAwait(false);
            await connection.SignInAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch (Exception e)
        {
            connection.Abort(e);
            throw;
        }
    }

    public void TrackOpenFile(int change)
    {
        Interlocked.Add(ref openFiles, change);
        MarkUsed();
    }

    public void MarkUsed() => Volatile.Write(ref lastUsed, Environment.TickCount64);

    /// <summary>Connects to a share, or returns the connection that already exists.</summary>
    public async Task<SmbTree> GetTreeAsync(string share, CancellationToken cancellationToken)
    {
        Task<SmbTree>? task;
        lock (trees)
        {
            if (!trees.TryGetValue(share, out task) || task.IsFaulted || task.IsCanceled)
            {
                task = Blocking.RunOnThread(() => ConnectTreeAsync(share));
                trees[share] = task;
            }
        }

        return await Blocking.WaitFor(task, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Forgets a share that the server no longer knows, so that the next call connects to it again.</summary>
    public void ForgetTree(SmbTree tree)
    {
        lock (trees)
        {
            if (trees.TryGetValue(tree.Share, out var task) && task.IsCompletedSuccessfully && task.Result == tree)
            {
                trees.Remove(tree.Share);
            }
        }
    }

    /// <summary>
    /// Sends a request and returns the response, whatever its status. If the session expired, signs in and sends it once more:
    /// the server refuses such a request before doing anything.
    /// </summary>
    /// <param name="build">Makes the request for the credit it gets. It must not fail or wait.</param>
    /// <param name="wantedCredit">See <see cref="SmbCreditWindow.TakeAsync"/>.</param>
    /// <param name="tree">The share, or null when the request is not about one.</param>
    /// <param name="cleanUp">Runs when the caller cancelled but the server still did the work, for example to close a file it opened.</param>
    /// <param name="cancellationToken">Cancels the request on the server as well.</param>
    public async Task<SmbResponse> SendAsync(Func<SmbCredit, SmbRequest> build, int wantedCredit, SmbTree? tree, Action<SmbResponse>? cleanUp, CancellationToken cancellationToken)
    {
        var sent = await StartAsync(build, wantedCredit, tree, cancellationToken).ConfigureAwait(false);
        return await FinishAsync(sent, cleanUp, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a request without waiting for its answer. The caller must pass it to <see cref="FinishAsync"/> or <see cref="Abandon"/>.</summary>
    public async ValueTask<SmbSentRequest> StartAsync(Func<SmbCredit, SmbRequest> build, int wantedCredit, SmbTree? tree, CancellationToken cancellationToken)
    {
        if (DateTimeOffset.UtcNow >= renewAt)
        {
            await RenewSignInAsync(signInCount, isExpired: false, cancellationToken).ConfigureAwait(false);
        }

        var usedSignIn = signInCount;
        return await credits.TakeAsync(wantedCredit, credit => Begin(build, wantedCredit, tree, usedSignIn, credit), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Like <see cref="StartAsync"/>, but returns null instead of waiting for credit or a new sign-in. For work that nobody waits for yet.</summary>
    public SmbSentRequest? TryStart(Func<SmbCredit, SmbRequest> build, int wantedCredit, SmbTree? tree)
    {
        var usedSignIn = signInCount;
        return DateTimeOffset.UtcNow < renewAt && credits.TryTake(wantedCredit, out var credit)
            ? Begin(build, wantedCredit, tree, usedSignIn, credit)
            : null;
    }

    /// <summary>Returns the answer to a request that was sent. See <see cref="SendAsync"/>.</summary>
    public async Task<SmbResponse> FinishAsync(SmbSentRequest sent, Action<SmbResponse>? cleanUp, CancellationToken cancellationToken)
    {
        for (var isRetry = false; ; isRetry = true)
        {
            var response = await WaitOrAbandonAsync(sent, cleanUp, cancellationToken).ConfigureAwait(false);
            if (response.Status != NtStatus.NetworkSessionExpired || isRetry)
            {
                if (response.Status == NtStatus.UserSessionDeleted)
                {
                    Abort(new IOException($"The server {Server} ended the session."));
                }
                else if (response.Status == NtStatus.NetworkNameDeleted && sent.Tree is { } tree)
                {
                    ForgetTree(tree);
                }

                return response;
            }

            response.Dispose();
            await RenewSignInAsync(sent.UsedSignIn, isExpired: true, cancellationToken).ConfigureAwait(false);
            sent = await StartAsync(sent.Build!, sent.WantedCredit, sent.Tree, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Waits until a request is answered. Cancelling gives up the wait, not the request.</summary>
    public Task WaitAsync(SmbSentRequest sent, CancellationToken cancellationToken) => WaitForResponseAsync(sent, cancellationToken);

    /// <summary>Tells the server to stop working on a request, and drops the answer.</summary>
    public void Abandon(SmbSentRequest sent, Action<SmbResponse>? cleanUp = null) => _ = Blocking.Detach(() => AbandonAsync(sent, cleanUp));

    /// <summary>Signs out and closes the connection.</summary>
    public async ValueTask DisposeAsync()
    {
        if (closed is null && keys is not null)
        {
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                using var response = await ExchangeAsync(static () => new(SmbCommand.Logoff, 4, 4), isHandshake: false, deadline.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException)
            {
                // The server also ends the session when the connection closes.
            }
        }

        Abort(new IOException($"The connection to the file server {Server} was closed, because it was idle or its Kerberos context was disposed."));
    }

    /// <summary>Closes the connection and fails everything that waits for it.</summary>
    public void Abort(Exception reason)
    {
        if (Interlocked.CompareExchange(ref closed, reason, null) is not null)
        {
            return;
        }

        stream.Dispose();
        credits.Close(reason);
        // Wakes the sending thread, which then ends.
        outgoing.Add(default);
        foreach (var id in pending.Keys)
        {
            if (pending.TryRemove(id, out var request))
            {
                request.Completion.TrySetException(Lost());
            }
        }
    }

    private static async Task<Socket> ConnectAsync(string server, KerberosContext context, SmbConnectionOptions options, CancellationToken cancellationToken)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            // Finds a dead server while no request waits. Requests have their own timeout.
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 30);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 5);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 4);
            socket.SendTimeout = (int)options.ResponseTimeout.TotalMilliseconds;

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(options.ConnectTimeout);
            var addresses = options.Relay is { } relay ? [relay.Address] : await FindAddressesAsync(server, context, deadline.Token).ConfigureAwait(false);
            await Blocking.WaitFor(ConnectSocketAsync(socket, addresses, options.Relay?.Port ?? Port, deadline.Token)).ConfigureAwait(false);
            return socket;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            socket.Dispose();
            var reason = e is SocketException ? e.Message : $"It did not answer within {options.ConnectTimeout.TotalSeconds:0} seconds.";
            // ERROR_BAD_NETPATH, which Windows reports for a server that cannot be reached.
            throw new IOException($"Could not connect to the file server '{server}' on port {Port}. {reason}", e) { HResult = unchecked((int)0x80070035) };
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task<IPAddress[]> FindAddressesAsync(string server, KerberosContext context, CancellationToken cancellationToken)
    {
        try
        {
            return await Blocking.WaitFor(Dns.GetHostAddressesAsync(server, cancellationToken)).ConfigureAwait(false);
        }
        catch (SocketException) when (!server.Contains('.'))
        {
            // Windows adds the domain to a short name such as \\FS01, which DFS links often contain. A container knows no domain to add.
            string realm;
            try
            {
                realm = await context.GetRealmAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (KerberosException e)
            {
                throw new IOException($@"Could not sign in to \\{server}. {e.Message}", e);
            }

            return await Blocking.WaitFor(Dns.GetHostAddressesAsync($"{server}.{realm.ToLowerInvariant()}", cancellationToken)).ConfigureAwait(false);
        }
    }

    private static async Task<bool> ConnectSocketAsync(Socket socket, IPAddress[] addresses, int port, CancellationToken cancellationToken)
    {
        await socket.ConnectAsync(addresses, port, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task NegotiateAsync(CancellationToken cancellationToken)
    {
        using var response = await ExchangeAsync(BuildNegotiate, isHandshake: true, cancellationToken).ConfigureAwait(false);
        SmbError.ThrowIfFailed(response.Status, $@"\\{Server}");
        AddToHandshakeHash(response.Message);

        var body = response.FixedBody(64);
        Dialect = (SmbDialect)BinaryPrimitives.ReadUInt16LittleEndian(body[4..]);
        if (!options.Dialects.Contains(Dialect))
        {
            throw new SmbProtocolException($"The server {Server} does not support SMB 3.");
        }

        serverSecurityMode = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
        serverId = new Guid(body.Slice(8, 16));
        serverCapabilities = (SmbCapabilities)BinaryPrimitives.ReadUInt32LittleEndian(body[24..]);
        // Without multi-credit support, one request can carry only 64 KiB.
        var largest = serverCapabilities.HasFlag(SmbCapabilities.LargeMtu) ? 8 * 1024 * 1024 : SmbCredit.BytesPerCredit;
        MaxTransact = ReadLimit(body[28..], largest);
        MaxRead = ReadLimit(body[32..], largest);
        MaxWrite = ReadLimit(body[36..], largest);

        if (Dialect == SmbDialect.Smb311)
        {
            ReadContexts(response, BinaryPrimitives.ReadInt32LittleEndian(body[60..]), BinaryPrimitives.ReadUInt16LittleEndian(body[6..]));
        }
        else if (serverCapabilities.HasFlag(SmbCapabilities.Encryption))
        {
            Cipher = SmbCipher.Aes128Ccm;
        }

        static int ReadLimit(ReadOnlySpan<byte> field, int largest) =>
            (int)Math.Clamp(BinaryPrimitives.ReadUInt32LittleEndian(field), 4096, (uint)largest);
    }

    private SmbRequest BuildNegotiate()
    {
        var hasContexts = options.Dialects.Contains(SmbDialect.Smb311);
        var contexts = new MemoryStream();
        if (hasContexts)
        {
            WriteContext(contexts, 1, [1, 0, 32, 0, 1, 0, .. RandomNumberGenerator.GetBytes(32)]);
            WriteContext(contexts, 2, [(byte)options.Ciphers.Count, 0, .. options.Ciphers.SelectMany(c => new[] { (byte)c, (byte)0 })]);
        }

        var dialectsEnd = 36 + (2 * options.Dialects.Count);
        var contextsStart = (SmbRequest.HeaderLength + dialectsEnd + 7) / 8 * 8;
        var bodyLength = hasContexts ? contextsStart - SmbRequest.HeaderLength + (int)contexts.Length : dialectsEnd;
        var request = new SmbRequest(SmbCommand.Negotiate, 36, bodyLength);
        offeredCapabilities = SmbCapabilities.Dfs | SmbCapabilities.LargeMtu | SmbCapabilities.Encryption;

        var body = request.Body;
        BinaryPrimitives.WriteUInt16LittleEndian(body[2..], (ushort)options.Dialects.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(body[4..], SigningRequired);
        BinaryPrimitives.WriteUInt32LittleEndian(body[8..], (uint)offeredCapabilities);
        clientId.TryWriteBytes(body[12..]);
        if (hasContexts)
        {
            BinaryPrimitives.WriteInt32LittleEndian(body[28..], contextsStart);
            BinaryPrimitives.WriteUInt16LittleEndian(body[32..], 2);
            contexts.ToArray().CopyTo(body[(contextsStart - SmbRequest.HeaderLength)..]);
        }

        for (var i = 0; i < options.Dialects.Count; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(body[(36 + (2 * i))..], (ushort)options.Dialects[i]);
        }

        return request;

        static void WriteContext(MemoryStream target, byte type, byte[] data)
        {
            while (target.Length % 8 != 0)
            {
                target.WriteByte(0);
            }

            target.Write([type, 0, (byte)data.Length, 0, 0, 0, 0, 0]);
            target.Write(data);
        }
    }

    private const ushort SigningRequired = 2;

    private void ReadContexts(SmbResponse response, int offset, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var header = response.Data(offset, 8);
            var type = BinaryPrimitives.ReadUInt16LittleEndian(header);
            var length = BinaryPrimitives.ReadUInt16LittleEndian(header[2..]);
            var data = response.Data(offset + 8, length);
            // With no signing context in the request, the server uses AES-CMAC.
            if (type == 2 && data.Length >= 4)
            {
                var chosen = (SmbCipher)BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
                Cipher = chosen == SmbCipher.None || options.Ciphers.Contains(chosen)
                    ? chosen
                    : throw new SmbProtocolException("The server chose an encryption method that was not offered.");
            }

            offset = (offset + 8 + length + 7) / 8 * 8;
        }
    }

    /// <summary>Signs in on a new connection, or again on a session whose ticket runs out. The keys stay the same in the second case.</summary>
    private async Task SignInAsync(CancellationToken cancellationToken)
    {
        KerberosTicket ticket;
        try
        {
            ticket = await context.GetTicketAsync("cifs/" + Server, cancellationToken).ConfigureAwait(false);
        }
        catch (KerberosException e)
        {
            throw new IOException($@"Could not sign in to \\{Server}. {e.Message}", e);
        }

        var isFirst = keys is null;
        using var response = await ExchangeAsync(() =>
        {
            var request = new SmbRequest(SmbCommand.SessionSetup, 25, 24 + ticket.Token.Length);
            request.Body[3] = (byte)SigningRequired;
            BinaryPrimitives.WriteUInt32LittleEndian(request.Body[4..], (uint)SmbCapabilities.Dfs);
            BinaryPrimitives.WriteUInt16LittleEndian(request.Body[12..], SmbRequest.HeaderLength + 24);
            BinaryPrimitives.WriteUInt16LittleEndian(request.Body[14..], (ushort)ticket.Token.Length);
            ticket.Token.Span.CopyTo(request.Body[24..]);
            return request;
        }, isHandshake: isFirst, cancellationToken).ConfigureAwait(false);
        if (response.Status != NtStatus.Success)
        {
            throw new IOException(
                $@"The server \\{Server} refused the sign-in of this account ({response.Status}, 0x{(uint)response.Status:X8}). "
                + (response.Status == NtStatus.MoreProcessingRequired
                    ? "It asks for a sign-in method other than Kerberos."
                    : "Check that the account may sign in to it, that the name in the path is the server's own, and that the clocks agree."));
        }

        if (isFirst)
        {
            var flags = BinaryPrimitives.ReadUInt16LittleEndian(response.FixedBody(8)[2..]);
            if ((flags & 0x3) != 0)
            {
                throw new SmbProtocolException($"The server {Server} signed this account in as a guest, which has no protection against changed data.");
            }

            var created = new SmbSessionKeys(Dialect, Cipher, ticket.SessionKey.Span, handshakeHash);
            if (!response.IsSignedWith(created.Incoming))
            {
                created.Dispose();
                throw new SmbProtocolException($"The sign-in response of {Server} has a wrong signature.");
            }

            sessionId = response.SessionId;
            encryptsSession = (flags & 0x4) != 0;
            keys = created;
        }

        (renewAt, expiresAt) = (ticket.RenewAt, ticket.ExpiresAt);
        Interlocked.Increment(ref signInCount);
    }

    private async Task RenewSignInAsync(int usedSignIn, bool isExpired, CancellationToken cancellationToken)
    {
        Task<bool> task;
        lock (renewal)
        {
            if (signInCount != usedSignIn)
            {
                // Another request already did it.
                return;
            }

            if (renewing is not { IsCompleted: false })
            {
                // Not cancellable, because a session that is halfway through a sign-in is of no use to the other callers.
                renewing = Blocking.RunOnThread(async () =>
                {
                    await SignInAsync(CancellationToken.None).ConfigureAwait(false);
                    return true;
                });
            }

            task = renewing;
        }

        try
        {
            await Blocking.WaitFor(task, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException) when (!isExpired && closed is null && DateTimeOffset.UtcNow < expiresAt)
        {
            // The session still works. Try again soon, but not on every request.
            renewAt = DateTimeOffset.UtcNow.AddSeconds(30);
        }
    }

    private async Task<SmbTree> ConnectTreeAsync(string share)
    {
        var name = $@"\\{Server}\{share}";
        var length = Encoding.Unicode.GetByteCount(name);
        using var response = await SendAsync(_ =>
        {
            var request = new SmbRequest(SmbCommand.TreeConnect, 9, 8 + length);
            BinaryPrimitives.WriteUInt16LittleEndian(request.Body[4..], SmbRequest.HeaderLength + 8);
            BinaryPrimitives.WriteUInt16LittleEndian(request.Body[6..], (ushort)length);
            Encoding.Unicode.GetBytes(name, request.Body[8..]);
            return request;
        }, 1, null, null, CancellationToken.None).ConfigureAwait(false);
        SmbError.ThrowIfFailed(response.Status, name);

        var body = response.FixedBody(16);
        var mustEncrypt = (BinaryPrimitives.ReadUInt32LittleEndian(body[4..]) & 0x8000) != 0;
        var isDfs = (BinaryPrimitives.ReadUInt32LittleEndian(body[8..]) & 0x8) != 0;
        if (mustEncrypt && Cipher == SmbCipher.None)
        {
            throw new SmbProtocolException($"The share {name} requires encryption, but the server offers none.");
        }

        var tree = new SmbTree(share, response.TreeId, mustEncrypt, isDfs);
        if (Dialect != SmbDialect.Smb311)
        {
            await ValidateNegotiateAsync(tree).ConfigureAwait(false);
        }

        return tree;
    }

    /// <summary>
    /// Before SMB 3.1.1, the first messages are not covered by the keys. This asks the server, in a signed message,
    /// to confirm them, so that nobody in between can force weaker settings.
    /// </summary>
    private async Task ValidateNegotiateAsync(SmbTree tree)
    {
        const uint ValidateNegotiateInfo = 0x00140204;
        var input = new byte[24 + (2 * options.Dialects.Count)];
        BinaryPrimitives.WriteUInt32LittleEndian(input, (uint)offeredCapabilities);
        clientId.TryWriteBytes(input.AsSpan(4));
        BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(20), SigningRequired);
        BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(22), (ushort)options.Dialects.Count);
        for (var i = 0; i < options.Dialects.Count; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(24 + (2 * i)), (ushort)options.Dialects[i]);
        }

        using var response = await IoControlAsync(tree, ValidateNegotiateInfo, input, 24, CancellationToken.None).ConfigureAwait(false);
        var output = response.Status == NtStatus.Success ? ReadIoControlOutput(response) : [];
        var isSame = output.Length >= 24
            && BinaryPrimitives.ReadUInt32LittleEndian(output) == (uint)serverCapabilities
            && new Guid(output.Slice(4, 16)) == serverId
            && BinaryPrimitives.ReadUInt16LittleEndian(output[20..]) == serverSecurityMode
            && BinaryPrimitives.ReadUInt16LittleEndian(output[22..]) == (ushort)Dialect;
        if (!isSame)
        {
            var error = new SmbProtocolException($"The server {Server} did not confirm the connection settings. Something between this machine and the server may have changed them.");
            Abort(error);
            throw error;
        }
    }

    public Task<SmbResponse> IoControlAsync(SmbTree tree, uint code, byte[] input, int maxOutput, CancellationToken cancellationToken) =>
        SendAsync(_ =>
        {
            var request = new SmbRequest(SmbCommand.IoControl, 57, 56 + Math.Max(1, input.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(request.Body[4..], code);
            NoFile.CopyTo(request.Body[8..]);
            BinaryPrimitives.WriteInt32LittleEndian(request.Body[24..], SmbRequest.HeaderLength + 56);
            BinaryPrimitives.WriteInt32LittleEndian(request.Body[28..], input.Length);
            BinaryPrimitives.WriteInt32LittleEndian(request.Body[44..], maxOutput);
            BinaryPrimitives.WriteUInt32LittleEndian(request.Body[48..], 1);
            input.CopyTo(request.Body[56..]);
            return request;
        }, 1, tree, null, cancellationToken);

    public static ReadOnlySpan<byte> ReadIoControlOutput(SmbResponse response)
    {
        var body = response.FixedBody(48);
        return response.Data(BinaryPrimitives.ReadInt32LittleEndian(body[32..]), BinaryPrimitives.ReadInt32LittleEndian(body[36..]));
    }

    private bool IsEncrypted(SmbTree? tree) => encryptsSession || tree?.MustEncrypt == true;

    /// <summary>Sends a request that signs in or out, which is not repeated when the session expired.</summary>
    private async Task<SmbResponse> ExchangeAsync(Func<SmbRequest> build, bool isHandshake, CancellationToken cancellationToken)
    {
        var sent = await credits.TakeAsync(1, credit =>
        {
            var request = build();
            // The server accepts a sign-in only as a signed, readable message.
            var isEncrypted = !isHandshake && request.Command != SmbCommand.SessionSetup && IsEncrypted(null);
            return Begin(request, new(credit, isHandshake, isEncrypted, null));
        }, cancellationToken).ConfigureAwait(false);
        return await WaitOrAbandonAsync(sent, null, cancellationToken).ConfigureAwait(false);
    }

    private SmbSentRequest Begin(Func<SmbCredit, SmbRequest> build, int wantedCredit, SmbTree? tree, int usedSignIn, SmbCredit credit) =>
        Begin(build(credit), new(credit, isHandshake: false, IsEncrypted(tree), tree) { Build = build, WantedCredit = wantedCredit, UsedSignIn = usedSignIn });

    /// <summary>Hands a request to the sending thread.</summary>
    private SmbSentRequest Begin(SmbRequest request, SmbSentRequest entry)
    {
        pending[entry.Credit.MessageId] = entry;
        if (closed is not null)
        {
            // Whoever closed the connection may have missed this one.
            pending.TryRemove(entry.Credit.MessageId, out _);
            request.Dispose();
            throw Lost();
        }

        outgoing.Add((request, entry));
        return entry;
    }

    private async Task<SmbResponse> WaitOrAbandonAsync(SmbSentRequest sent, Action<SmbResponse>? cleanUp, CancellationToken cancellationToken)
    {
        try
        {
            return await WaitForResponseAsync(sent, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Abandon(sent, cleanUp);
            throw;
        }
    }

    private async Task<SmbResponse> WaitForResponseAsync(SmbSentRequest entry, CancellationToken cancellationToken)
    {
        for (var timeout = options.ResponseTimeout; ; timeout = entry.GetTimeLeft(options.ResponseTimeout))
        {
            try
            {
                // A wait with a time limit leaves a task that is not complete, and the await below then throws the timeout.
                var isAnswered = !Blocking.IsActive || Wait(entry.Completion.Task, timeout, cancellationToken);
                return await entry.Completion.Task.WaitAsync(isAnswered ? timeout : TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException) when (entry.AsyncId != 0)
            {
                // The server said that this one takes time, for example because another client holds the file.
                return await Blocking.WaitFor(entry.Completion.Task, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException) when (entry.GetTimeLeft(options.ResponseTimeout) > TimeSpan.Zero)
            {
                // It was sent later than this wait began. If the server takes no requests at all, sending fails by itself.
            }
            catch (TimeoutException e)
            {
                Abort(new IOException($"The file server {Server} did not answer within {options.ResponseTimeout.TotalSeconds:0} seconds.", e));
                throw Lost();
            }
        }
    }

    private static bool Wait(Task task, TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            return task.Wait((int)timeout.TotalMilliseconds, cancellationToken);
        }
        catch (AggregateException)
        {
            return true;
        }
    }

    /// <summary>Asks the server to stop, then waits for its answer in the background, because the answer returns credit.</summary>
    private async Task AbandonAsync(SmbSentRequest entry, Action<SmbResponse>? cleanUp)
    {
        try
        {
            if (!entry.IsAnswered)
            {
                outgoing.Add((new(SmbCommand.Cancel, 4, 4), entry));
            }

            using var response = await WaitForResponseAsync(entry, CancellationToken.None).ConfigureAwait(false);
            if (response.Status == NtStatus.Success)
            {
                cleanUp?.Invoke(response);
            }
        }
        catch (IOException)
        {
            // The connection is gone, and with it everything that needed cleaning up. Nobody else looks at the error.
            _ = entry.Completion.Task.Exception;
        }
    }

    /// <summary>
    /// Sends all requests, on a thread of its own. If callers took turns instead, one that waits for a free thread could hold up
    /// the callers that block all of them.
    /// </summary>
    private void Send()
    {
        while (true)
        {
            var (request, entry) = outgoing.Take();
            using (request)
            {
                if (request is not null && closed is null)
                {
                    try
                    {
                        Transmit(request, entry);
                        continue;
                    }
                    catch (Exception e)
                    {
                        Abort(e);
                    }
                }
            }

            while (outgoing.TryTake(out var unsent))
            {
                unsent.Request?.Dispose();
            }

            return;
        }
    }

    private void Transmit(SmbRequest request, SmbSentRequest entry)
    {
        var isCancel = request.Command == SmbCommand.Cancel;
        var credit = isCancel ? entry.Credit with { Charge = 0 } : entry.Credit;
        var creditRequest = isCancel ? 0 : credit.Charge + Math.Clamp(CreditTarget - credits.Available, 0, 64);
        request.WriteHeader(credit, creditRequest, sessionId, entry.Tree?.Id ?? 0, isCancel ? entry.AsyncId : 0);
        if (entry.IsHandshake)
        {
            AddToHandshakeHash(request.Message);
        }
        else if (!entry.IsEncrypted)
        {
            request.Sign(keys!.Outgoing);
        }

        if (!isCancel)
        {
            entry.MarkSent();
        }

        if (entry.IsEncrypted)
        {
            var packet = request.GetPacket(keys!.Sealer!, sessionId, out var size);
            stream.Write(packet, 0, size);
            ArrayPool<byte>.Shared.Return(packet);
        }
        else
        {
            stream.Write(request.GetPacket());
        }

        MarkUsed();
    }

    /// <summary>Reads all responses, on a thread of its own, so that they arrive even when the thread pool is busy.</summary>
    private void Receive()
    {
        try
        {
            var prefix = new byte[4];
            while (true)
            {
                stream.ReadExactly(prefix);
                var length = BinaryPrimitives.ReadInt32BigEndian(prefix);
                if (length is < SmbRequest.HeaderLength or > MaxPacket)
                {
                    throw new SmbProtocolException($"The server {Server} sent something that is not SMB.");
                }

                var buffer = ArrayPool<byte>.Shared.Rent(length);
                SmbResponse? response = null;
                try
                {
                    stream.ReadExactly(buffer, 0, length);
                    response = Unwrap(buffer, length, out var wasEncrypted);
                    if (Accept(response, wasEncrypted))
                    {
                        response = null;
                        buffer = null;
                    }
                }
                finally
                {
                    if (response is not null)
                    {
                        response.Dispose();
                    }
                    else if (buffer is not null)
                    {
                        ArrayPool<byte>.Shared.Return(buffer);
                    }
                }
            }
        }
        catch (Exception e)
        {
            Abort(e is SmbProtocolException ? e : new IOException($"The connection to the file server {Server} was lost.", e));
        }
    }

    private SmbResponse Unwrap(byte[] buffer, int length, out bool wasEncrypted)
    {
        wasEncrypted = buffer[0] == 0xFD;
        var start = 0;
        if (wasEncrypted)
        {
            if (keys?.Opener is not { } opener || length < SmbSealer.HeaderLength + SmbRequest.HeaderLength)
            {
                throw new SmbProtocolException($"The server {Server} sent an unexpected encrypted message.");
            }

            try
            {
                opener.Open(buffer.AsSpan(0, length));
            }
            catch (CryptographicException e)
            {
                throw new SmbProtocolException($"A message from {Server} was changed on the way.", e);
            }

            start = SmbSealer.HeaderLength;
        }

        return BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(start)) == 0xFE534D42
            ? new(buffer, start, length - start)
            : throw new SmbProtocolException($"The server {Server} sent something that is not SMB 2 or 3.");
    }

    /// <summary>Checks a response and hands it to the caller that waits for it. Returns false when nobody does.</summary>
    private bool Accept(SmbResponse response, bool wasEncrypted)
    {
        // Messages that the server starts itself. The client takes no oplocks or leases, so none of them matter.
        if (response.MessageId == ulong.MaxValue)
        {
            return false;
        }

        if (!pending.TryGetValue(response.MessageId, out var entry))
        {
            throw new SmbProtocolException($"The server {Server} answered a request that was not sent.");
        }

        var isInterim = response.Status == NtStatus.Pending && response.Flags.HasFlag(SmbHeaderFlags.Async);
        if (entry.IsEncrypted && !wasEncrypted)
        {
            throw new SmbProtocolException($"The server {Server} answered an encrypted request without encryption.");
        }

        // An interim response carries no result and need not be signed. The first sign-in checks its own response.
        if (!wasEncrypted && !entry.IsHandshake && !isInterim && !response.IsSignedWith(keys!.Incoming))
        {
            throw new SmbProtocolException($"A message from {Server} has a wrong signature.");
        }

        credits.Grant(response.CreditsGranted);
        if (isInterim)
        {
            entry.AsyncId = response.AsyncId;
            return false;
        }

        pending.TryRemove(response.MessageId, out _);
        MarkUsed();
        return entry.Answer(response);
    }

    private void AddToHandshakeHash(ReadOnlySpan<byte> message)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        hash.AppendData(handshakeHash);
        hash.AppendData(message);
        handshakeHash = hash.GetHashAndReset();
    }

    private IOException Lost() => new(closed!.Message, closed);
}

/// <summary>A request that is on its way to the server or waits for its answer.</summary>
internal sealed class SmbSentRequest(SmbCredit credit, bool isHandshake, bool isEncrypted, SmbTree? tree)
{
    private long sentAt;
    private ulong asyncId;
    private long answeredAt;

    public TaskCompletionSource<SmbResponse> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Makes the request again, for a session that expired.</summary>
    public Func<SmbCredit, SmbRequest>? Build { get; init; }

    public int WantedCredit { get; init; }

    public int UsedSignIn { get; init; }

    public SmbCredit Credit => credit;

    public bool IsHandshake => isHandshake;

    public bool IsEncrypted => isEncrypted;

    public SmbTree? Tree => tree;

    public bool IsAnswered => Completion.Task.IsCompleted;

    /// <summary>How long the answer took, in <see cref="Stopwatch"/> ticks, whenever the caller looks at it.</summary>
    public long Latency => Volatile.Read(ref answeredAt) - Volatile.Read(ref sentAt);

    /// <summary>The number the server gave a request that takes long, or 0.</summary>
    public ulong AsyncId
    {
        get => Volatile.Read(ref asyncId);
        set => Volatile.Write(ref asyncId, value);
    }

    public void MarkSent() => Volatile.Write(ref sentAt, Stopwatch.GetTimestamp());

    /// <summary>What is left of the time the server has to answer, in whole milliseconds. It starts when the request is sent.</summary>
    public TimeSpan GetTimeLeft(TimeSpan limit)
    {
        var start = Volatile.Read(ref sentAt);
        // Never negative, because a wait of -1 ms has no end.
        return start == 0 ? limit : TimeSpan.FromMilliseconds(Math.Max(0, Math.Ceiling((limit - Stopwatch.GetElapsedTime(start)).TotalMilliseconds)));
    }

    public bool Answer(SmbResponse response)
    {
        Volatile.Write(ref answeredAt, Stopwatch.GetTimestamp());
        return Completion.TrySetResult(response);
    }
}

/// <summary>A connected share.</summary>
internal sealed record SmbTree(string Share, uint Id, bool MustEncrypt, bool IsDfs);
