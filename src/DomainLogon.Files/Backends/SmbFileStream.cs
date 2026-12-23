using System.Diagnostics;
using DomainLogon.Files.Protocol;

namespace DomainLogon.Files.Backends;

/// <summary>
/// A seekable stream over an open file. Like FileStream, it is for one caller at a time. It reads ahead and writes behind, as much as
/// the network needs. <see cref="FileStreamOptions.BufferSize"/> counts only for random access, or to turn all buffering off.
/// </summary>
internal sealed class SmbFileStream : Stream
{
    private readonly SmbOpenFile file;
    private readonly FileAccess access;
    private readonly bool isShared;
    private readonly long appendStart = -1;
    private readonly SmbReadAhead reader;
    private readonly SmbWriteBehind writer;

    // Calls of this size or more go to the server as they are.
    private readonly int directSize;

    private long position;
    private long length;
    private bool isDisposed;

    public SmbFileStream(SmbOpenFile file, FileStreamOptions options, TransferBudget budget)
    {
        this.file = file;
        access = options.Access;
        isShared = options.Share.HasFlag(FileShare.Write);
        length = file.Entry.Length;
        if (options.Mode == FileMode.Append)
        {
            appendStart = position = length;
        }

        var hasBuffer = options.BufferSize > 1;
        var isSequential = hasBuffer && !options.Options.HasFlag(FileOptions.RandomAccess);
        directSize = isSequential ? int.MaxValue : hasBuffer ? options.BufferSize : 0;
        var size = isSequential ? TransferWindow.SmallestRequest : options.BufferSize;
        var now = Stopwatch.GetTimestamp();
        reader = new(file, isSequential && CanRead ? new(budget, file.Connection.ReadLatency, isReading: true, now) : null, size);
        writer = new(file, isSequential && CanWrite ? new(budget, file.Connection.WriteLatency, isReading: false, now) : null, size);
    }

    public override bool CanRead => !isDisposed && access.HasFlag(FileAccess.Read);

    public override bool CanWrite => !isDisposed && access.HasFlag(FileAccess.Write);

    public override bool CanSeek => !isDisposed;

    public override long Length
    {
        get
        {
            ThrowIfDisposed();
            if (isShared)
            {
                // Another program can change it at any time.
                length = Blocking.Run(() => file.QueryAsync(CancellationToken.None)).Length;
            }

            return Math.Max(length, writer.UnwrittenEnd);
        }
    }

    public override long Position
    {
        get
        {
            ThrowIfDisposed();
            return position;
        }

        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            Seek(value, SeekOrigin.Begin);
        }
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        ThrowIfDisposed();
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => position + offset,
            SeekOrigin.End => Length + offset,
            _ => throw new ArgumentException("Invalid seek origin.", nameof(origin))
        };
        if (target < 0)
        {
            throw new IOException("An attempt was made to move the position before the beginning of the file.");
        }

        if (target < appendStart)
        {
            throw new IOException("The position cannot move before the data that existed when the file was opened to append.");
        }

        return position = target;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return TryReadBuffered(buffer.AsSpan(offset, count), out var read)
            ? read
            : Blocking.Run(() => ReadAsync(buffer.AsMemory(offset, count)).AsTask());
    }

    public override int Read(Span<byte> buffer) => TryReadBuffered(buffer, out var read) ? read : base.Read(buffer);

    public override int ReadByte()
    {
        Span<byte> one = stackalloc byte[1];
        return Read(one) == 0 ? -1 : one[0];
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (TryReadBuffered(buffer.Span, out var read))
        {
            return read;
        }

        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        if (buffer.Length >= directSize)
        {
            read = await file.ReadAsync(position, buffer, cancellationToken).ConfigureAwait(false);
            position += read;
            return read;
        }

        do
        {
            ReadOnlyMemory<byte> data;
            try
            {
                // What others write must not be missed, so data is fetched early only when the file is closed to other writers.
                data = await reader.GetAsync(position + read, length, canReadAhead: !isShared, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (read > 0)
            {
                // The caller gets what is there. Otherwise a caller that tries again after short waits might never get further.
                break;
            }

            if (data.Length == 0)
            {
                break;
            }

            var count = Math.Min(data.Length, buffer.Length - read);
            data[..count].CopyTo(buffer[read..]);
            read += count;
        }
        while (buffer.Length >= TransferWindow.SmallestRequest && read < buffer.Length && position + read < length);

        position += read;
        return read;
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        if (!TryWriteBuffered(buffer.AsSpan(offset, count)))
        {
            Blocking.Run(() => WriteAsync(buffer.AsMemory(offset, count)).AsTask());
        }
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (!TryWriteBuffered(buffer))
        {
            base.Write(buffer);
        }
    }

    public override void WriteByte(byte value) => Write([value]);

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (TryWriteBuffered(buffer.Span))
        {
            return;
        }

        reader.Clear();
        if (buffer.Length >= directSize)
        {
            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
            await file.WriteAsync(position, buffer, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await writer.WriteAsync(position, buffer, cancellationToken).ConfigureAwait(false);
        }

        position += buffer.Length;
        length = Math.Max(length, position);
    }

    /// <summary>Sends everything to the server. As with FileStream, the server can still hold it in memory.</summary>
    public override void Flush() => Blocking.Run(() => FlushAsync(CancellationToken.None));

    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        return writer.FlushAsync(cancellationToken);
    }

    public override void SetLength(long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        ThrowIfCannotWrite();
        if (value < appendStart)
        {
            throw new IOException("The file cannot become shorter than it was when it was opened to append.");
        }

        Blocking.Run(async () =>
        {
            await writer.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            await file.SetLengthAsync(value, CancellationToken.None).ConfigureAwait(false);
        });
        reader.Clear();
        length = value;
        position = Math.Min(position, value);
    }

    public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
    {
        ValidateCopyToArguments(destination, bufferSize);
        ThrowIfCannotRead();
        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        var end = isShared ? (await file.QueryAsync(cancellationToken).ConfigureAwait(false)).Length : length;
        while (await reader.GetAsync(position, end, canReadAhead: true, cancellationToken).ConfigureAwait(false) is { Length: > 0 } data)
        {
            await destination.WriteAsync(data, cancellationToken).ConfigureAwait(false);
            position += data.Length;
        }
    }

    public override void CopyTo(Stream destination, int bufferSize) => Blocking.Run(() => CopyToAsync(destination, bufferSize, CancellationToken.None));

    public override async ValueTask DisposeAsync()
    {
        if (isDisposed)
        {
            return;
        }

        try
        {
            if (!writer.HasFailed)
            {
                await writer.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            isDisposed = true;
            reader.Dispose();
            writer.Dispose();
            await file.DisposeAsync().ConfigureAwait(false);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Blocking.Run(() => DisposeAsync().AsTask());
        }
    }

    private bool TryReadBuffered(Span<byte> target, out int read)
    {
        ThrowIfCannotRead();
        read = 0;
        if (target.Length == 0)
        {
            return true;
        }

        // Writing drops what was read, so data that is held is never older than a write.
        if (target.Length >= TransferWindow.SmallestRequest || !reader.TryGet(position, out var data))
        {
            return false;
        }

        read = Math.Min(target.Length, data.Length);
        data.Span[..read].CopyTo(target);
        position += read;
        return true;
    }

    private bool TryWriteBuffered(ReadOnlySpan<byte> source)
    {
        ThrowIfCannotWrite();
        if (source.Length > 0 && !writer.TryAdd(position, source))
        {
            return false;
        }

        position += source.Length;
        length = Math.Max(length, position);
        return true;
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(isDisposed, this);

    private void ThrowIfCannotRead()
    {
        ThrowIfDisposed();
        if (!access.HasFlag(FileAccess.Read))
        {
            throw new NotSupportedException("Stream does not support reading.");
        }
    }

    private void ThrowIfCannotWrite()
    {
        ThrowIfDisposed();
        if (!access.HasFlag(FileAccess.Write))
        {
            throw new NotSupportedException("Stream does not support writing.");
        }
    }
}
