namespace DomainPass.Files.Protocol;

/// <summary>Permission to send one request. The charge is 1 for every 64 KiB that the request sends or asks for.</summary>
internal readonly record struct SmbCredit(ulong MessageId, int Charge)
{
    public const int BytesPerCredit = 64 * 1024;
}

/// <summary>Counts the requests that the server lets this client have open, and numbers them.</summary>
internal sealed class SmbCreditWindow
{
    private readonly Lock sync = new();
    private readonly Queue<(TaskCompletionSource<SmbCredit> Waiter, int Wanted)> waiters = new();
    private int available = 1;
    private ulong nextMessageId;
    private Exception? closed;

    public int Available => Volatile.Read(ref available);

    /// <summary>
    /// Waits for credit. It can give less than wanted, but at least 1, because a large request must not wait for
    /// credit that the server never offers. A credit that was given must be sent, or the numbering has a gap.
    /// </summary>
    public async ValueTask<SmbCredit> TakeAsync(int wanted, CancellationToken cancellationToken)
    {
        TaskCompletionSource<SmbCredit> waiter;
        lock (sync)
        {
            if (closed is not null)
            {
                throw new IOException(closed.Message, closed);
            }

            if (available > 0 && waiters.Count == 0)
            {
                return Take(wanted);
            }

            waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
            waiters.Enqueue((waiter, wanted));
        }

        await using var registration = cancellationToken.UnsafeRegister(static (state, token) => ((TaskCompletionSource<SmbCredit>)state!).TrySetCanceled(token), waiter).ConfigureAwait(false);
        return await Blocking.WaitFor(waiter.Task, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Like <see cref="TakeAsync"/>, but fails when there is no credit or others wait for it.</summary>
    public bool TryTake(int wanted, out SmbCredit credit)
    {
        lock (sync)
        {
            var isFree = closed is null && available > 0 && waiters.Count == 0;
            credit = isFree ? Take(wanted) : default;
            return isFree;
        }
    }

    public void Grant(int credits)
    {
        lock (sync)
        {
            available += credits;
            while (available > 0 && waiters.TryDequeue(out var next))
            {
                var credit = Take(next.Wanted);
                if (!next.Waiter.TrySetResult(credit))
                {
                    // The caller gave up, so the numbers go back.
                    available += credit.Charge;
                    nextMessageId = credit.MessageId;
                }
            }
        }
    }

    public void Close(Exception reason)
    {
        lock (sync)
        {
            closed ??= reason;
            while (waiters.TryDequeue(out var next))
            {
                next.Waiter.TrySetException(new IOException(reason.Message, reason));
            }
        }
    }

    private SmbCredit Take(int wanted)
    {
        var credit = new SmbCredit(nextMessageId, Math.Clamp(wanted, 1, available));
        available -= credit.Charge;
        nextMessageId += (ulong)credit.Charge;
        return credit;
    }
}
