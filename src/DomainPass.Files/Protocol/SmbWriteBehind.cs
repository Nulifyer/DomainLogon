using System.Buffers;
using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace DomainPass.Files.Protocol;

/// <summary>
/// Collects data that is written and sends it in blocks, without waiting for each answer. An error therefore appears at a later
/// call, and every call after it fails too. For one caller at a time.
/// </summary>
/// <param name="file">The file to write.</param>
/// <param name="window">How much may wait for an answer, or null for one block at a time.</param>
/// <param name="blockSize">The size of a block when there is no window.</param>
internal sealed class SmbWriteBehind(SmbOpenFile file, TransferWindow? window, int blockSize) : IDisposable
{
    // The data stays here until the server has it, because an expired session makes the client send it again.
    private readonly Queue<(SmbSentTransfer Transfer, byte[] Data, int Length)> sent = new();
    private long inFlight;
    private byte[]? block;
    private long blockStart;
    private int blockLength;
    private int count;
    private ExceptionDispatchInfo? failure;

    /// <summary>Whether a call already threw because the server did not take the data.</summary>
    public bool HasFailed => failure is not null;

    /// <summary>Where the data ends that the server may not have yet, or 0.</summary>
    public long UnwrittenEnd => sent.Count > 0 || count > 0 ? blockStart + count : 0;

    /// <summary>Adds data to the current block. Returns false when that needs more than a copy.</summary>
    public bool TryAdd(long position, ReadOnlySpan<byte> data)
    {
        if (block is null || position != blockStart + count || data.Length >= blockLength - count)
        {
            return false;
        }

        data.CopyTo(block.AsSpan(count));
        count += data.Length;
        return true;
    }

    /// <param name="position">Where the data belongs.</param>
    /// <param name="data">The data. It is copied.</param>
    /// <param name="cancellationToken">Stops this call. Data of earlier calls is still written.</param>
    public async ValueTask WriteAsync(long position, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        failure?.Throw();
        if (UnwrittenEnd != 0 && position != blockStart + count)
        {
            // Blocks that overlap must arrive in order.
            await FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        while (data.Length > 0)
        {
            if (block is null)
            {
                blockLength = window?.RequestSize ?? blockSize;
                block = ArrayPool<byte>.Shared.Rent(blockLength);
                (blockStart, count) = (position, 0);
            }

            var length = Math.Min(blockLength - count, data.Length);
            data.Span[..length].CopyTo(block.AsSpan(count));
            count += length;
            position += length;
            data = data[length..];
            if (count == blockLength)
            {
                await SendBlockAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Sends everything and waits until the server has it.</summary>
    public async Task FlushAsync(CancellationToken cancellationToken)
    {
        failure?.Throw();
        if (count > 0)
        {
            await SendBlockAsync(cancellationToken).ConfigureAwait(false);
        }

        while (sent.Count > 0)
        {
            await SettleAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Gives everything back. What was not flushed is lost.</summary>
    public void Dispose()
    {
        Drop();
        window?.Dispose();
    }

    private async ValueTask SendBlockAsync(CancellationToken cancellationToken)
    {
        while (sent.TryPeek(out var oldest) && (oldest.Transfer.Request.IsAnswered || inFlight + count > (window?.Size ?? 0)))
        {
            await SettleAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            var transfer = await file.StartWriteAsync(blockStart, block.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            sent.Enqueue((transfer, block!, count));
        }
        catch (Exception e) when (!IsCancellation(e, cancellationToken))
        {
            Fail(e);
            throw;
        }

        inFlight += count;
        (block, blockStart, count) = (null, blockStart + count, 0);
    }

    /// <summary>Waits for the oldest block. When the caller cancels, it stays on its way.</summary>
    private async ValueTask SettleAsync(CancellationToken cancellationToken)
    {
        var (transfer, data, length) = sent.Peek();
        try
        {
            var start = Stopwatch.GetTimestamp();
            await file.Connection.WaitAsync(transfer.Request, cancellationToken).ConfigureAwait(false);
            var waited = Stopwatch.GetTimestamp() - start;
            var written = await file.FinishWriteAsync(transfer, CancellationToken.None).ConfigureAwait(false);
            if (written < length)
            {
                await file.WriteAsync(transfer.Start + written, data.AsMemory(written, length - written), CancellationToken.None).ConfigureAwait(false);
            }

            sent.Dequeue();
            inFlight -= length;
            ArrayPool<byte>.Shared.Return(data);
            window?.Add(length, waited, Stopwatch.GetTimestamp());
        }
        catch (Exception e) when (!IsCancellation(e, cancellationToken))
        {
            Fail(e);
            throw;
        }
    }

    private static bool IsCancellation(Exception e, CancellationToken cancellationToken) =>
        e is OperationCanceledException && cancellationToken.IsCancellationRequested;

    private void Fail(Exception e)
    {
        failure = ExceptionDispatchInfo.Capture(e);
        Drop();
    }

    private void Drop()
    {
        while (sent.TryDequeue(out var dropped))
        {
            file.Connection.Abandon(dropped.Transfer.Request);
            ArrayPool<byte>.Shared.Return(dropped.Data);
        }

        if (block is not null)
        {
            ArrayPool<byte>.Shared.Return(block);
            block = null;
        }

        (inFlight, count) = (0, 0);
    }
}
