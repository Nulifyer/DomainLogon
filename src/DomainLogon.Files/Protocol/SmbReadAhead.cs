using System.Diagnostics;

namespace DomainLogon.Files.Protocol;

/// <summary>
/// Reads a file in parts and asks for the next ones while the caller works on the last. For one caller at a time.
/// </summary>
/// <param name="file">The file to read.</param>
/// <param name="window">How much may be on its way, or null to never read ahead.</param>
/// <param name="requestSize">The size of a request when nothing is read ahead.</param>
internal sealed class SmbReadAhead(SmbOpenFile file, TransferWindow? window, int requestSize) : IDisposable
{
    private readonly Queue<SmbSentTransfer> sent = new();
    private SmbSentTransfer? current;
    private long inFlight;
    private long sentEnd;
    private SmbData part;
    private long partStart;
    private long partEnd = -1;
    private bool isSequential;

    /// <summary>Returns the data at a position that has already arrived.</summary>
    public bool TryGet(long position, out ReadOnlyMemory<byte> data)
    {
        var isHeld = position >= partStart && position < partStart + part.Memory.Length;
        data = isHeld ? part.Memory[(int)(position - partStart)..] : default;
        return isHeld;
    }

    /// <summary>Returns the data at a position, at least one byte, or nothing at the end of the file. It is valid until the next call.</summary>
    /// <param name="position">Where to read.</param>
    /// <param name="end">Where the file is expected to end. Nothing after it is asked for in advance.</param>
    /// <param name="canReadAhead">Whether to ask for more than this call needs.</param>
    /// <param name="cancellationToken">Stops the wait. The data stays on its way for the next call, so repeated short waits get there too.</param>
    public async ValueTask<ReadOnlyMemory<byte>> GetAsync(long position, long end, bool canReadAhead, CancellationToken cancellationToken)
    {
        if (TryGet(position, out var held))
        {
            return held;
        }

        if (position != partEnd)
        {
            // Most callers read a file from its start to its end. After a jump, only a second read in a row shows that.
            isSequential = position == 0 && partEnd < 0;
            Clear();
            partEnd = position;
        }

        ReleasePart();
        var ahead = canReadAhead && isSequential ? window : null;
        if (current is null)
        {
            if (sent.TryPeek(out var next) && next.Start == position)
            {
                current = sent.Dequeue();
            }
            else
            {
                // Nothing is on its way for this place: it is the first one, or an earlier answer was short or failed.
                var limit = next?.Start ?? (position < end ? end : long.MaxValue);
                current = await file.StartReadAsync(position, (int)Math.Min(ahead?.RequestSize ?? requestSize, limit - position), cancellationToken).ConfigureAwait(false);
                sentEnd = next is null ? current.End : sentEnd;
                inFlight += current.End - current.Start;
            }
        }

        Fill(ahead, end);
        var start = Stopwatch.GetTimestamp();
        try
        {
            await file.Connection.WaitAsync(current.Request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!canReadAhead)
        {
            // Others may write to the file until the next call, which must see it.
            Clear();
            throw;
        }

        var waited = Stopwatch.GetTimestamp() - start;
        SmbData data;
        try
        {
            data = await file.FinishReadAsync(current, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            inFlight -= current.End - current.Start;
            current = null;
        }

        if (data.Memory.Length == 0)
        {
            // The file can still grow, so the next call asks again.
            Clear();
            return default;
        }

        part = data;
        partStart = position;
        partEnd = position + data.Memory.Length;
        isSequential = true;
        ahead?.Add(data.Memory.Length, waited, Stopwatch.GetTimestamp());
        Fill(ahead, end);
        return data.Memory;
    }

    /// <summary>Drops everything that arrived or is on its way.</summary>
    public void Clear()
    {
        ReleasePart();
        if (current is not null)
        {
            file.Connection.Abandon(current.Request);
            current = null;
        }

        while (sent.TryDequeue(out var dropped))
        {
            file.Connection.Abandon(dropped.Request);
        }

        inFlight = 0;
        partEnd = -1;
        window?.Reset(Stopwatch.GetTimestamp());
    }

    public void Dispose()
    {
        Clear();
        window?.Dispose();
    }

    private void Fill(TransferWindow? ahead, long end)
    {
        while (ahead is not null && sentEnd < end && inFlight + ahead.RequestSize <= ahead.Size)
        {
            var next = file.TryStartRead(sentEnd, (int)Math.Min(ahead.RequestSize, end - sentEnd));
            if (next is null)
            {
                return;
            }

            sent.Enqueue(next);
            sentEnd = next.End;
            inFlight += next.End - next.Start;
        }
    }

    private void ReleasePart()
    {
        part.Dispose();
        part = default;
    }
}
