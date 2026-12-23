using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace DomainLogon.Files.Protocol;

/// <summary>
/// Collects data that is written and sends it in blocks, without waiting for each answer. An error therefore appears at a later
/// call, and every call after it fails too. For one caller at a time.
/// </summary>
/// <param name="file">The file to write.</param>
/// <param name="window">How much may wait for an answer, or null for one block at a time.</param>
/// <param name="blockSize">The size of a block when there is no window.</param>
internal sealed class SmbWriteBehind(SmbOpenFile file, TransferWindow? window, int blockSize) : IDisposable
{
    // A block stays here until the server has its data, because an expired session makes the client send it again.
    private readonly Queue<(SmbSentTransfer Transfer, SmbWriteBlock Block)> sent = new();
    private long inFlight;
    private SmbWriteBlock? block;
    private long end;
    private ExceptionDispatchInfo? failure;

    /// <summary>Whether a call already threw because the server did not take the data.</summary>
    public bool HasFailed => failure is not null;

    /// <summary>Where the data ends that the server may not have yet, or 0.</summary>
    public long UnwrittenEnd => sent.Count > 0 || block is not null ? end : 0;

    /// <summary>Adds data to the current block. Returns false when that needs more than a copy.</summary>
    public bool TryAdd(long position, ReadOnlySpan<byte> data)
    {
        if (block is null || position != end || data.Length >= block.Free)
        {
            return false;
        }

        block.Add(data);
        end += data.Length;
        return true;
    }

    /// <param name="position">Where the data belongs.</param>
    /// <param name="data">The data. It is copied.</param>
    /// <param name="cancellationToken">Stops this call. Data of earlier calls is still written.</param>
    public async ValueTask WriteAsync(long position, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        failure?.Throw();
        if (UnwrittenEnd != 0 && position != end)
        {
            // Blocks that overlap must arrive in order.
            await FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        end = position;
        while (data.Length > 0)
        {
            block ??= new(position, window?.RequestSize ?? blockSize);
            var length = Math.Min(block.Free, data.Length);
            block.Add(data.Span[..length]);
            position = end += length;
            data = data[length..];
            if (block.Free == 0)
            {
                await SendBlockAsync(block, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Sends everything and waits until the server has it.</summary>
    public async Task FlushAsync(CancellationToken cancellationToken)
    {
        failure?.Throw();
        if (block is not null)
        {
            await SendBlockAsync(block, cancellationToken).ConfigureAwait(false);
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

    private async ValueTask SendBlockAsync(SmbWriteBlock full, CancellationToken cancellationToken)
    {
        while (sent.TryPeek(out var oldest) && (oldest.Transfer.Request.IsAnswered || inFlight + full.Count > (window?.Size ?? 0)))
        {
            await SettleAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            sent.Enqueue((await file.StartWriteAsync(full, cancellationToken).ConfigureAwait(false), full));
        }
        catch (Exception e) when (!IsCancellation(e, cancellationToken))
        {
            Fail(e);
            throw;
        }

        inFlight += full.Count;
        block = null;
    }

    /// <summary>Waits for the oldest block. When the caller cancels, it stays on its way.</summary>
    private async ValueTask SettleAsync(CancellationToken cancellationToken)
    {
        var (transfer, written) = sent.Peek();
        try
        {
            var start = Stopwatch.GetTimestamp();
            await file.Connection.WaitAsync(transfer.Request, cancellationToken).ConfigureAwait(false);
            var waited = Stopwatch.GetTimestamp() - start;
            var count = await file.FinishWriteAsync(transfer, CancellationToken.None).ConfigureAwait(false);
            if (count < written.Count)
            {
                await file.WriteAsync(written.Start + count, written.Data[count..], CancellationToken.None).ConfigureAwait(false);
            }

            sent.Dequeue();
            inFlight -= written.Count;
            window?.Add(written.Count, waited, Stopwatch.GetTimestamp());
            written.Dispose();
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
            dropped.Block.Dispose();
        }

        block?.Dispose();
        block = null;
        inFlight = 0;
    }
}
