using System.Diagnostics;
using System.Numerics;

namespace DomainLogon.Files.Protocol;

/// <summary>What the open files of one client may hold in buffers together.</summary>
internal sealed class TransferBudget(int perFile, long total)
{
    private long used;
    private int count;

    /// <summary>The most that one file may hold.</summary>
    public int PerFile { get; } = Math.Max(perFile, TransferWindow.Smallest);

    public long Used => Volatile.Read(ref used);

    public static TransferBudget For(KerberosOptions options) =>
        // In a container this is what .NET may use of the container's limit, not of the machine.
        new(options.MaxFileBufferSize, options.MaxTotalFileBufferSize ?? GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 8);

    public void Open(int size)
    {
        Interlocked.Add(ref used, size);
        Interlocked.Increment(ref count);
    }

    public void Close(int size)
    {
        Interlocked.Add(ref used, -size);
        Interlocked.Decrement(ref count);
    }

    /// <summary>Returns the size that a file gets instead of the one it has, when it would like to have another.</summary>
    public int Change(int size, int wanted)
    {
        var inUse = Used;
        if (inUse > total && size > total / Math.Max(1, Volatile.Read(ref count)))
        {
            // New files get their first buffer even when there is no room, so the large ones make room for them.
            wanted = Math.Min(wanted, size / 2);
        }
        else if (wanted > size && inUse + wanted - size > total)
        {
            wanted = size;
        }

        wanted = Math.Max(wanted, TransferWindow.Smallest);
        Interlocked.Add(ref used, wanted - size);
        return wanted;
    }
}

/// <summary>
/// The shortest time in which a server answered lately. It stands for the network and the server without a queue,
/// because requests that wait behind others take longer.
/// </summary>
internal sealed class LowestLatency
{
    // Long enough to have seen an idle moment, short enough to notice another route.
    private static readonly long Period = 10 * Stopwatch.Frequency;
    private readonly Lock sync = new();
    private long current = long.MaxValue;
    private long previous = long.MaxValue;
    private long since;

    public void Add(long elapsed, long now)
    {
        lock (sync)
        {
            if (now - since > Period)
            {
                (previous, current, since) = (current, long.MaxValue, now);
            }

            current = Math.Min(current, elapsed);
        }
    }

    /// <summary>Returns the shortest time, or null before the first answer.</summary>
    public long? Get()
    {
        lock (sync)
        {
            var lowest = Math.Min(current, previous);
            return lowest == long.MaxValue ? null : lowest;
        }
    }
}

/// <summary>
/// How much of one file is on its way at once. It follows the network: twice what arrives in one round trip keeps a connection busy,
/// and more only waits in a queue. A slow reader makes it small again. See .agents/reference/transfer-window.md for the measurements.
/// </summary>
internal sealed class TransferWindow : IDisposable
{
    public const int Smallest = 256 * 1024;
    private const int Start = 512 * 1024;

    // A fast network answers so quickly that the rule asks for next to nothing. Overlapping a few requests still helps there.
    private const int SmallestWhileWaiting = 1024 * 1024;
    private const int LargestRequest = 1024 * 1024;

    // A request and its header must fit a pooled buffer, whose sizes are powers of two.
    private const int HeaderRoom = 64 * 1024;

    private readonly TransferBudget budget;
    private readonly LowestLatency latency;
    private readonly bool isReading;
    private long roundStart;
    private long roundBytes;
    private long roundWait;
    private int readyRounds;
    private int isClosed;

    public TransferWindow(TransferBudget budget, LowestLatency latency, bool isReading, long now)
    {
        this.budget = budget;
        this.latency = latency;
        this.isReading = isReading;
        roundStart = now;
        Size = Math.Min(Start, budget.PerFile);
        budget.Open(Size);
    }

    /// <summary>Gives back the share of a stream that the caller forgot to close.</summary>
    ~TransferWindow() => Release();

    public static int SmallestRequest => Smallest - HeaderRoom;

    public int Size { get; private set; }

    /// <summary>The size of the next request: small enough to have several on their way, large enough to be worth its header.</summary>
    public int RequestSize => (int)Math.Clamp(BitOperations.RoundUpToPowerOf2((uint)Size / 8), Smallest, LargestRequest) - HeaderRoom;

    /// <summary>Counts data that arrived or was accepted, and adjusts the size once for each window of it.</summary>
    /// <param name="count">The number of bytes.</param>
    /// <param name="waited">How long the caller had to wait for it.</param>
    /// <param name="now">The current timestamp.</param>
    public void Add(int count, long waited, long now)
    {
        roundBytes += count;
        roundWait += waited;
        var elapsed = now - roundStart;
        if (latency.Get() is not { } lowest || roundBytes < Size || elapsed < lowest)
        {
            return;
        }

        // Data that lies ready every time means that the reader is slow. A writer needs no such check: what it does not fill costs nothing.
        readyRounds = isReading && roundWait < elapsed / 20 ? readyRounds + 1 : 0;
        var least = readyRounds >= 3 ? Smallest : SmallestWhileWaiting;
        var wanted = Math.Max(2.0 * roundBytes / Math.Max(elapsed, 1) * lowest, least);
        Resize((int)Math.Min(Math.Clamp(wanted, Size / 2, Size * 2.0), budget.PerFile));
        (roundStart, roundBytes, roundWait) = (now, 0, 0);
    }

    /// <summary>Starts again, because the reader jumped to another place or reached the end.</summary>
    public void Reset(long now)
    {
        Resize(Math.Min(Start, budget.PerFile));
        (roundStart, roundBytes, roundWait, readyRounds) = (now, 0, 0, 0);
    }

    public void Dispose()
    {
        Release();
        GC.SuppressFinalize(this);
    }

    private void Resize(int size) => Size = budget.Change(Size, size);

    private void Release()
    {
        if (Interlocked.Exchange(ref isClosed, 1) == 0)
        {
            budget?.Close(Size);
        }
    }
}
