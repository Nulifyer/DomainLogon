using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

namespace DomainPass.Files.Protocol;

/// <summary>A file or directory that is open on the server. Safe for parallel reads and writes at different offsets.</summary>
internal sealed class SmbOpenFile : IAsyncDisposable
{
    // Large transfers run as several requests at once, because one at a time waits a round trip for each.
    // 64 KiB less than 1 MiB, so that a request fits a pooled buffer of 1 MiB with its header.
    private const int TransferSize = 960 * 1024;
    private const int ParallelTransfers = 8;
    private const int DirectoryBufferSize = 64 * 1024;

    private readonly SmbConnection connection;
    private readonly SmbTree tree;
    private readonly byte[] id;
    private readonly string path;
    private int isClosed;

    private SmbOpenFile(SmbConnection connection, SmbTree tree, SmbLocation location, string path, byte[] id, SmbEntry entry)
    {
        this.connection = connection;
        this.tree = tree;
        this.path = path;
        Location = location;
        this.id = id;
        Entry = entry;
        connection.TrackOpenFile(1);
    }

    /// <summary>Closes a file that the caller forgot, so that it does not stay locked for others.</summary>
    ~SmbOpenFile() => _ = DisposeAsync().AsTask();

    /// <summary>What the file was like when it was opened.</summary>
    public SmbEntry Entry { get; }

    /// <summary>Where the file really is, which differs from the path it was opened with when DFS is in use.</summary>
    public SmbLocation Location { get; }

    public SmbTree Tree => tree;

    public SmbConnection Connection => connection;

    public static async Task<SmbOpenFile> OpenAsync(
        SmbConnection connection,
        SmbTree tree,
        SmbLocation location,
        SmbLocation requested,
        SmbAccess access,
        FileShare share,
        SmbDisposition disposition,
        SmbCreateOptions options,
        FileAttributes attributes,
        CancellationToken cancellationToken)
    {
        // On a DFS share, the server needs the whole path to find links in it.
        var name = Encoding.Unicode.GetBytes(tree.IsDfs ? $@"{location.Server}\{location.Share}\{location.Path}".TrimEnd('\\') : location.Path);
        using var response = await connection.SendAsync(_ =>
        {
            var request = new SmbRequest(SmbCommand.Create, 57, 56 + Math.Max(1, name.Length)) { IsDfs = tree.IsDfs };
            var body = request.Body;
            BinaryPrimitives.WriteUInt32LittleEndian(body[4..], 2); // Impersonation
            BinaryPrimitives.WriteUInt32LittleEndian(body[24..], (uint)access);
            BinaryPrimitives.WriteUInt32LittleEndian(body[28..], (uint)attributes);
            BinaryPrimitives.WriteUInt32LittleEndian(body[32..], (uint)(share & (FileShare.ReadWrite | FileShare.Delete)));
            BinaryPrimitives.WriteUInt32LittleEndian(body[36..], (uint)disposition);
            BinaryPrimitives.WriteUInt32LittleEndian(body[40..], (uint)options);
            BinaryPrimitives.WriteUInt16LittleEndian(body[44..], SmbRequest.HeaderLength + 56);
            BinaryPrimitives.WriteUInt16LittleEndian(body[46..], (ushort)name.Length);
            name.CopyTo(body[56..]);
            return request;
        }, 1, tree, late => _ = Read(late).DisposeAsync().AsTask(), cancellationToken).ConfigureAwait(false);
        SmbError.ThrowIfFailed(response.Status, requested.ToString());
        return Read(response);

        SmbOpenFile Read(SmbResponse created)
        {
            var body = created.FixedBody(80);
            var entry = SmbEntry.Read(
                requested.Path[(requested.Path.LastIndexOf('\\') + 1)..],
                body[8..],
                BinaryPrimitives.ReadUInt32LittleEndian(body[56..]),
                BinaryPrimitives.ReadInt64LittleEndian(body[48..]));
            return new(connection, tree, location, requested.ToString(), body.Slice(64, 16).ToArray(), entry);
        }
    }

    /// <summary>Fills the buffer from the file. Returns less only at the end of the file.</summary>
    public async Task<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (buffer.Length <= TransferSize)
        {
            return await ReadPartAsync(offset, buffer, cancellationToken).ConfigureAwait(false);
        }

        var total = 0;
        var running = new Queue<(Task<int> Task, int Wanted)>();
        try
        {
            for (var next = 0; next < buffer.Length || running.Count > 0;)
            {
                while (next < buffer.Length && running.Count < ParallelTransfers)
                {
                    var length = Math.Min(TransferSize, buffer.Length - next);
                    var part = buffer.Slice(next, length);
                    var start = offset + next;
                    running.Enqueue((Blocking.Detach(() => ReadPartAsync(start, part, cancellationToken)), length));
                    next += length;
                }

                var (task, wanted) = running.Peek();
                var count = await Blocking.WaitFor(task).ConfigureAwait(false);
                running.Dequeue();
                total += count;
                if (count < wanted)
                {
                    break;
                }
            }
        }
        finally
        {
            // They write into the caller's buffer, so none may outlive this call.
            await SettleAsync(running.Select(r => r.Task)).ConfigureAwait(false);
        }

        return total;
    }

    public async Task WriteAsync(long offset, ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
    {
        if (buffer.Length <= TransferSize)
        {
            await WritePartAsync(offset, buffer, cancellationToken).ConfigureAwait(false);
            return;
        }

        var running = new Queue<Task<bool>>();
        try
        {
            for (var next = 0; next < buffer.Length || running.Count > 0;)
            {
                while (next < buffer.Length && running.Count < ParallelTransfers)
                {
                    var length = Math.Min(TransferSize, buffer.Length - next);
                    var part = buffer.Slice(next, length);
                    var start = offset + next;
                    running.Enqueue(Blocking.Detach(() => WritePartAsync(start, part, cancellationToken)));
                    next += length;
                }

                await Blocking.WaitFor(running.Peek()).ConfigureAwait(false);
                _ = running.Dequeue();
            }
        }
        finally
        {
            await SettleAsync(running).ConfigureAwait(false);
        }
    }

    /// <summary>Asks for data without waiting for it. The server can send less, and it sends nothing at the end of the file.</summary>
    public async Task<SmbSentTransfer> StartReadAsync(long offset, int length, CancellationToken cancellationToken)
    {
        length = Math.Min(length, connection.MaxRead);
        return new(await connection.StartAsync(BuildRead(offset, length), CreditsFor(length), tree, cancellationToken).ConfigureAwait(false), offset, length);
    }

    /// <summary>Like <see cref="StartReadAsync"/>, but returns null when the server has no room for a request that nobody waits for yet.</summary>
    public async Task<SmbSentTransfer?> TryStartReadAsync(long offset, int length)
    {
        length = Math.Min(length, connection.MaxRead);
        var sent = await connection.TryStartAsync(BuildRead(offset, length), CreditsFor(length), tree).ConfigureAwait(false);
        return sent is null ? null : new(sent, offset, length);
    }

    public async Task<SmbData> FinishReadAsync(SmbSentTransfer sent, CancellationToken cancellationToken)
    {
        var response = await connection.FinishAsync(sent.Request, null, cancellationToken).ConfigureAwait(false);
        try
        {
            if (response.Status == NtStatus.EndOfFile)
            {
                response.Dispose();
                return default;
            }

            SmbError.ThrowIfFailed(response.Status, path);
            var body = response.FixedBody(16);
            var data = response.DataMemory(body[2], BinaryPrimitives.ReadInt32LittleEndian(body[4..]));
            if (data.Length > sent.Length)
            {
                throw new SmbProtocolException("The server sent more data than was asked for.");
            }

            Record(connection.ReadLatency, sent.Request, data.Length);
            return new(response, data);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <summary>Sends as much of the data as the server has room for, without waiting until it is written. The data must not change before the answer.</summary>
    public async Task<SmbSentTransfer> StartWriteAsync(long offset, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        var source = data[..Math.Min(data.Length, connection.MaxWrite)];
        var sent = await connection.StartAsync(credit =>
        {
            var part = source.Span[..Math.Min(source.Length, credit.Charge * SmbCredit.BytesPerCredit)];
            var request = new SmbRequest(SmbCommand.Write, 49, 48 + part.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(request.Body[2..], SmbRequest.HeaderLength + 48);
            BinaryPrimitives.WriteInt32LittleEndian(request.Body[4..], part.Length);
            BinaryPrimitives.WriteInt64LittleEndian(request.Body[8..], offset);
            id.CopyTo(request.Body[16..]);
            part.CopyTo(request.Body[48..]);
            return request;
        }, CreditsFor(source.Length), tree, cancellationToken).ConfigureAwait(false);
        return new(sent, offset, source.Length);
    }

    /// <summary>Returns how many bytes the server wrote, which can be less than there were.</summary>
    public async Task<int> FinishWriteAsync(SmbSentTransfer sent, CancellationToken cancellationToken)
    {
        using var response = await connection.FinishAsync(sent.Request, null, cancellationToken).ConfigureAwait(false);
        SmbError.ThrowIfFailed(response.Status, path);
        var written = BinaryPrimitives.ReadInt32LittleEndian(response.FixedBody(16)[4..]);
        if (written <= 0 || written > sent.Length)
        {
            throw new SmbProtocolException("The server reported a wrong number of written bytes.");
        }

        Record(connection.WriteLatency, sent.Request, written);
        return written;
    }

    /// <summary>Makes the server write everything it holds for this file to its disk.</summary>
    public async Task FlushAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync(SmbCommand.Flush, 24, 24, 8, cancellationToken).ConfigureAwait(false);
        SmbError.ThrowIfFailed(response.Status, path);
    }

    public async Task<SmbEntry> QueryAsync(CancellationToken cancellationToken)
    {
        // FileNetworkOpenInformation: the times, the sizes and the attributes in one structure.
        using var response = await SendAsync(SmbCommand.QueryInfo, 41, 40, 24, cancellationToken, static request =>
        {
            request.Body[2] = 1;
            request.Body[3] = 34;
            BinaryPrimitives.WriteInt32LittleEndian(request.Body[4..], 56);
        }).ConfigureAwait(false);
        SmbError.ThrowIfFailed(response.Status, path);
        var data = ReadOutput(response);
        return data.Length >= 52
            ? SmbEntry.Read(Entry.Name, data, BinaryPrimitives.ReadUInt32LittleEndian(data[48..]), BinaryPrimitives.ReadInt64LittleEndian(data[40..]))
            : throw new SmbProtocolException("The server's response is too short.");
    }

    public Task SetLengthAsync(long length, CancellationToken cancellationToken)
    {
        var data = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(data, length);
        return SetAsync(SmbFileInformation.EndOfFile, data, cancellationToken);
    }

    /// <summary>Changes the attributes and times that are not null.</summary>
    public Task SetBasicAsync(FileAttributes? attributes, DateTimeOffset? createdAt, DateTimeOffset? accessedAt, DateTimeOffset? writtenAt, CancellationToken cancellationToken)
    {
        var data = new byte[40];
        BinaryPrimitives.WriteInt64LittleEndian(data, SmbEntry.ToFileTime(createdAt));
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(8), SmbEntry.ToFileTime(accessedAt));
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(16), SmbEntry.ToFileTime(writtenAt));
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(32), attributes switch
        {
            null => 0,
            // 0 means "no change", so "no attributes" has a value of its own.
            0 => (uint)FileAttributes.Normal,
            _ => (uint)attributes.Value
        });
        return SetAsync(SmbFileInformation.Basic, data, cancellationToken);
    }

    /// <summary>Moves the file within its share.</summary>
    public async Task RenameAsync(SmbLocation destination, bool overwrite, CancellationToken cancellationToken)
    {
        var name = Encoding.Unicode.GetBytes(destination.Path);
        var data = new byte[20 + name.Length];
        data[0] = overwrite ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(16), name.Length);
        name.CopyTo(data, 20);
        await SetAsync(SmbFileInformation.Rename, data, cancellationToken, destination.ToString()).ConfigureAwait(false);
    }

    /// <summary>Deletes the file once every program has closed it.</summary>
    public Task DeleteAsync(CancellationToken cancellationToken) => SetAsync(SmbFileInformation.Disposition, [1], cancellationToken);

    /// <summary>Returns the next entries of this directory, or null after the last. The entries for the directory itself and its parent are left out.</summary>
    public async Task<List<SmbEntry>?> ListAsync(string pattern, bool restart, CancellationToken cancellationToken)
    {
        var name = Encoding.Unicode.GetBytes(pattern);
        using var response = await SendAsync(SmbCommand.QueryDirectory, 33, 32 + name.Length, 8, cancellationToken, request =>
        {
            request.Body[2] = (byte)SmbFileInformation.FullDirectory;
            request.Body[3] = restart ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteUInt16LittleEndian(request.Body[24..], SmbRequest.HeaderLength + 32);
            BinaryPrimitives.WriteUInt16LittleEndian(request.Body[26..], (ushort)name.Length);
            BinaryPrimitives.WriteInt32LittleEndian(request.Body[28..], Math.Min(DirectoryBufferSize, connection.MaxTransact));
            name.CopyTo(request.Body[32..]);
        }).ConfigureAwait(false);

        // A search that matches nothing is not an error, although the server reports one.
        if (response.Status is NtStatus.NoMoreFiles or NtStatus.NoSuchFile)
        {
            return null;
        }

        SmbError.ThrowIfFailed(response.Status, path);
        return ReadEntries(ReadOutput(response));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref isClosed, 1) != 0)
        {
            return;
        }

        GC.SuppressFinalize(this);
        try
        {
            if (!connection.IsClosed)
            {
                using var response = await SendAsync(SmbCommand.Close, 24, 24, 8, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
            // The server closes the file itself when the connection is gone.
        }
        finally
        {
            connection.TrackOpenFile(-1);
        }
    }

    // IO_REPARSE_TAG_DFS
    private const uint DfsLinkTag = 0x8000000A;

    internal static List<SmbEntry> ReadEntries(ReadOnlySpan<byte> data)
    {
        var entries = new List<SmbEntry>();
        while (true)
        {
            var nameLength = data.Length >= 68 ? BinaryPrimitives.ReadInt32LittleEndian(data[60..]) : -1;
            if (nameLength < 0 || nameLength > data.Length - 68)
            {
                throw new SmbProtocolException("The server's directory listing is malformed.");
            }

            var name = Encoding.Unicode.GetString(data.Slice(68, nameLength));
            // A name with a separator could make the caller write outside the folder it copies to.
            if (name.AsSpan().ContainsAny('\\', '/', '\0'))
            {
                throw new SmbProtocolException("The server's directory listing has an invalid file name.");
            }

            if (name is not ("." or ".."))
            {
                var entry = SmbEntry.Read(name, data[8..], BinaryPrimitives.ReadUInt32LittleEndian(data[56..]), BinaryPrimitives.ReadInt64LittleEndian(data[40..]));
                // For a link, the field for the size of extended attributes has the kind of link instead.
                var isDfsLink = entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && BinaryPrimitives.ReadUInt32LittleEndian(data[64..]) == DfsLinkTag;
                entries.Add(entry with { IsDfsLink = isDfsLink });
            }

            var next = BinaryPrimitives.ReadInt32LittleEndian(data);
            if (next == 0)
            {
                return entries;
            }

            if (next < 68 || next >= data.Length)
            {
                throw new SmbProtocolException("The server's directory listing is malformed.");
            }

            data = data[next..];
        }
    }

    private static ReadOnlySpan<byte> ReadOutput(SmbResponse response)
    {
        var body = response.FixedBody(8);
        return response.Data(BinaryPrimitives.ReadUInt16LittleEndian(body[2..]), BinaryPrimitives.ReadInt32LittleEndian(body[4..]));
    }

    private static void Record(LowestLatency latency, SmbSentRequest request, int length)
    {
        // A short answer says nothing about how long a full one takes.
        if (length >= SmbCredit.BytesPerCredit)
        {
            latency.Add(request.Latency, Stopwatch.GetTimestamp());
        }
    }

    private Func<SmbCredit, SmbRequest> BuildRead(long offset, int length) => credit =>
    {
        var request = new SmbRequest(SmbCommand.Read, 49, 49);
        BinaryPrimitives.WriteInt32LittleEndian(request.Body[4..], Math.Min(length, credit.Charge * SmbCredit.BytesPerCredit));
        BinaryPrimitives.WriteInt64LittleEndian(request.Body[8..], offset);
        id.CopyTo(request.Body[16..]);
        return request;
    };

    private static int CreditsFor(int length) => ((length - 1) / SmbCredit.BytesPerCredit) + 1;

    private static async Task SettleAsync<T>(IEnumerable<Task<T>> tasks)
    {
        foreach (var task in tasks)
        {
            await ((Task)Blocking.WaitFor(task)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task<int> ReadPartAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var sent = await StartReadAsync(offset + total, buffer.Length - total, cancellationToken).ConfigureAwait(false);
            using var data = await FinishReadAsync(sent, cancellationToken).ConfigureAwait(false);
            if (data.Memory.Length == 0)
            {
                break;
            }

            data.Memory.CopyTo(buffer[total..]);
            total += data.Memory.Length;
        }

        return total;
    }

    private async Task<bool> WritePartAsync(long offset, ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
    {
        while (buffer.Length > 0)
        {
            var sent = await StartWriteAsync(offset, buffer, cancellationToken).ConfigureAwait(false);
            var written = await FinishWriteAsync(sent, cancellationToken).ConfigureAwait(false);
            buffer = buffer[written..];
            offset += written;
        }

        return true;
    }

    private async Task SetAsync(SmbFileInformation kind, byte[] data, CancellationToken cancellationToken, string? target = null)
    {
        using var response = await SendAsync(SmbCommand.SetInfo, 33, 32 + data.Length, 16, cancellationToken, request =>
        {
            request.Body[2] = 1;
            request.Body[3] = (byte)kind;
            BinaryPrimitives.WriteInt32LittleEndian(request.Body[4..], data.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(request.Body[8..], SmbRequest.HeaderLength + 32);
            data.CopyTo(request.Body[32..]);
        }).ConfigureAwait(false);
        SmbError.ThrowIfFailed(response.Status, target ?? path);
    }

    /// <summary>Sends a request whose only common part is this file's ID, at the given place in the body.</summary>
    private Task<SmbResponse> SendAsync(SmbCommand command, ushort structureSize, int bodyLength, int idOffset, CancellationToken cancellationToken, Action<SmbRequest>? fill = null) =>
        connection.SendAsync(_ =>
        {
            var request = new SmbRequest(command, structureSize, bodyLength);
            id.CopyTo(request.Body[idOffset..]);
            fill?.Invoke(request);
            return request;
        }, 1, tree, null, cancellationToken);
}

/// <summary>A part of a file that was asked for or sent.</summary>
internal sealed record SmbSentTransfer(SmbSentRequest Request, long Start, int Length)
{
    /// <summary>Where the part ends that fits the credit. The rest needs another request.</summary>
    public long End { get; } = Start + Math.Min(Length, Request.Credit.Charge * SmbCredit.BytesPerCredit);
}

/// <summary>Data from the server, in the buffer it arrived in. Disposing it ends its use.</summary>
internal readonly record struct SmbData(SmbResponse? Response, ReadOnlyMemory<byte> Memory) : IDisposable
{
    public void Dispose() => Response?.Dispose();
}
