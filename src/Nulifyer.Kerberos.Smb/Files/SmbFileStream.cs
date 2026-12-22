using System.Buffers;
using Nulifyer.Kerberos.Smb.Protocol;

namespace Nulifyer.Kerberos.Smb.Files;

/// <summary>A seekable stream over an open file. Like FileStream, it is for one caller at a time.</summary>
internal sealed class SmbFileStream : Stream
{
    // Each request waits for a network round trip, so the buffer is larger than FileStream's 4 KiB.
    private const int DefaultBufferSize = 256 * 1024;
    private const int CopyBufferSize = 4 * 1024 * 1024;

    private readonly SmbOpenFile file;
    private readonly FileAccess access;
    private readonly bool isShared;
    private readonly int bufferSize;
    private readonly long appendStart = -1;

    // The buffer holds either data that was read or data that is still to be written.
    private byte[]? buffer;
    private long bufferStart;
    private int bufferCount;
    private bool isUnwritten;

    private long position;
    private long length;
    private bool isDisposed;

    public SmbFileStream(SmbOpenFile file, FileStreamOptions options)
    {
        this.file = file;
        access = options.Access;
        isShared = options.Share.HasFlag(FileShare.Write);
        length = file.Entry.Length;
        bufferSize = options.BufferSize <= 1 ? 0
            : options.Options.HasFlag(FileOptions.RandomAccess) ? options.BufferSize
            : Math.Max(options.BufferSize, DefaultBufferSize);
        if (options.Mode == FileMode.Append)
        {
            appendStart = position = length;
        }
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

            return Math.Max(length, isUnwritten ? bufferStart + bufferCount : 0);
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

        await WriteBufferAsync(cancellationToken).ConfigureAwait(false);
        if (buffer.Length >= bufferSize)
        {
            read = await file.ReadAsync(position, buffer, cancellationToken).ConfigureAwait(false);
            position += read;
            return read;
        }

        bufferCount = 0;
        this.buffer ??= ArrayPool<byte>.Shared.Rent(bufferSize);
        bufferCount = await file.ReadAsync(position, this.buffer.AsMemory(0, bufferSize), cancellationToken).ConfigureAwait(false);
        bufferStart = position;
        TryReadBuffered(buffer.Span, out read);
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

        await WriteBufferAsync(cancellationToken).ConfigureAwait(false);
        bufferCount = 0;
        if (buffer.Length >= bufferSize)
        {
            await file.WriteAsync(position, buffer, cancellationToken).ConfigureAwait(false);
            position += buffer.Length;
            length = Math.Max(length, position);
            return;
        }

        this.buffer ??= ArrayPool<byte>.Shared.Rent(bufferSize);
        TryWriteBuffered(buffer.Span);
    }

    /// <summary>Sends everything to the server. As with FileStream, the server can still hold it in memory.</summary>
    public override void Flush() => Blocking.Run(() => FlushAsync(CancellationToken.None));

    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        return WriteBufferAsync(cancellationToken);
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
            await WriteBufferAsync(CancellationToken.None).ConfigureAwait(false);
            await file.SetLengthAsync(value, CancellationToken.None).ConfigureAwait(false);
        });
        bufferCount = 0;
        length = value;
        position = Math.Min(position, value);
    }

    public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
    {
        ValidateCopyToArguments(destination, bufferSize);
        ThrowIfCannotRead();
        await WriteBufferAsync(cancellationToken).ConfigureAwait(false);

        // One buffer is written while the next is read.
        var size = (int)Math.Clamp(length - position, 1, CopyBufferSize);
        var current = ArrayPool<byte>.Shared.Rent(size);
        var next = ArrayPool<byte>.Shared.Rent(size);
        Task<int>? reading = null;
        try
        {
            var count = await file.ReadAsync(position, current.AsMemory(0, size), cancellationToken).ConfigureAwait(false);
            while (count > 0)
            {
                var (start, target) = (position + count, next.AsMemory(0, size));
                reading = Blocking.Detach(() => file.ReadAsync(start, target, cancellationToken));
                await destination.WriteAsync(current.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                position += count;
                count = await Blocking.WaitFor(reading).ConfigureAwait(false);
                (current, next) = (next, current);
            }
        }
        finally
        {
            if (reading is not null)
            {
                await ((Task)reading).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            ArrayPool<byte>.Shared.Return(current);
            ArrayPool<byte>.Shared.Return(next);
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
            await WriteBufferAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            isDisposed = true;
            if (Interlocked.Exchange(ref buffer, null) is { } rented)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }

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

        var offset = position - bufferStart;
        if (isUnwritten || offset < 0 || offset >= bufferCount)
        {
            return false;
        }

        read = Math.Min(target.Length, bufferCount - (int)offset);
        buffer.AsSpan((int)offset, read).CopyTo(target);
        position += read;
        return true;
    }

    private bool TryWriteBuffered(ReadOnlySpan<byte> source)
    {
        ThrowIfCannotWrite();
        if (source.Length == 0)
        {
            return true;
        }

        if (buffer is null || source.Length >= bufferSize)
        {
            return false;
        }

        if (!isUnwritten)
        {
            bufferStart = position;
            bufferCount = 0;
        }

        if (position != bufferStart + bufferCount || source.Length > bufferSize - bufferCount)
        {
            return false;
        }

        source.CopyTo(buffer.AsSpan(bufferCount));
        bufferCount += source.Length;
        isUnwritten = true;
        position += source.Length;
        return true;
    }

    private async Task WriteBufferAsync(CancellationToken cancellationToken)
    {
        if (isUnwritten)
        {
            await file.WriteAsync(bufferStart, buffer.AsMemory(0, bufferCount), cancellationToken).ConfigureAwait(false);
            length = Math.Max(length, bufferStart + bufferCount);
            isUnwritten = false;
            bufferCount = 0;
        }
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
