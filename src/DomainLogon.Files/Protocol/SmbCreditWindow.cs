namespace DomainLogon.Files.Protocol;

/// <summary>Permission to send one request. The charge is 1 for every 64 KiB that the request sends or asks for.</summary>
internal readonly record struct SmbCredit(ulong MessageId, int Charge)
{
    public const int BytesPerCredit = 64 * 1024;
}

/// <summary>Counts the requests that the server lets this client have open, and numbers them.</summary>
internal sealed class SmbCreditWindow
{
    private readonly Lock sync = new();
    private readonly LinkedList<Waiter> waiters = new();
    private int available = 1;
    private ulong nextMessageId;
    private Exception? closed;

    public int Available => Volatile.Read(ref available);

    /// <summary>
    /// Waits for credit and uses it. It can be less than wanted, but at least 1, because a large request must not wait for
    /// credit that the server never offers.
    /// </summary>
    /// <param name="wanted">The charge of the whole request.</param>
    /// <param name="use">
    /// Sends the request, or the numbering has a gap. It must not wait: it can run on the thread that grants the credit. If it ran
    /// after the wait instead, callers that wait for a free thread would hold credit that everyone else needs.
    /// </param>
    /// <param name="cancellationToken">Gives up the wait. It has no effect once the credit is in use.</param>
    public ValueTask<T> TakeAsync<T>(int wanted, Func<SmbCredit, T> use, CancellationToken cancellationToken)
    {
        SmbCredit credit;
        lock (sync)
        {
            if (closed is not null)
            {
                throw new IOException(closed.Message, closed);
            }

            if (available <= 0 || waiters.Count > 0)
            {
                var waiter = new Waiter<T>(wanted, use);
                waiters.AddLast(waiter);
                return WaitAsync(waiter, cancellationToken);
            }

            credit = Take(wanted);
        }

        return new(use(credit));
    }

    /// <summary>Takes credit only when there is some and nobody waits for it. It must be used like that of <see cref="TakeAsync"/>.</summary>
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
        }

        while (true)
        {
            Waiter next;
            SmbCredit credit;
            lock (sync)
            {
                if (available <= 0 || waiters.First is not { } first)
                {
                    return;
                }

                next = first.Value;
                waiters.RemoveFirst();
                credit = Take(next.Wanted);
            }

            next.Use(credit);
        }
    }

    public void Close(Exception reason)
    {
        lock (sync)
        {
            closed ??= reason;
            foreach (var waiter in waiters)
            {
                waiter.Fail(new IOException(reason.Message, reason));
            }

            waiters.Clear();
        }
    }

    private async ValueTask<T> WaitAsync<T>(Waiter<T> waiter, CancellationToken cancellationToken)
    {
        await using var registration = cancellationToken.UnsafeRegister((_, token) =>
        {
            lock (sync)
            {
                if (!waiters.Remove(waiter))
                {
                    return;
                }
            }

            waiter.Completion.TrySetCanceled(token);
        }, null).ConfigureAwait(false);
        return await Blocking.WaitFor(waiter.Completion.Task, CancellationToken.None).ConfigureAwait(false);
    }

    private SmbCredit Take(int wanted)
    {
        var credit = new SmbCredit(nextMessageId, Math.Clamp(wanted, 1, available));
        available -= credit.Charge;
        nextMessageId += (ulong)credit.Charge;
        return credit;
    }

    private abstract class Waiter(int wanted)
    {
        public int Wanted => wanted;

        public abstract void Use(SmbCredit credit);

        public abstract void Fail(Exception reason);
    }

    private sealed class Waiter<T>(int wanted, Func<SmbCredit, T> use) : Waiter(wanted)
    {
        public TaskCompletionSource<T> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void Use(SmbCredit credit)
        {
            try
            {
                Completion.TrySetResult(use(credit));
            }
            catch (Exception e)
            {
                Completion.TrySetException(e);
            }
        }

        public override void Fail(Exception reason) => Completion.TrySetException(reason);
    }
}
