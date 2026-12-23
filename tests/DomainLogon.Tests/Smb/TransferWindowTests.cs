using System.Diagnostics;
using DomainLogon.Files.Protocol;

namespace DomainLogon.Tests.Smb;

/// <summary>The rule for the size of a window, against networks that are made up.</summary>
public sealed class TransferWindowTests
{
    private const int KiB = 1024;
    private const int MiB = 1024 * KiB;
    private static readonly double TicksPerMillisecond = Stopwatch.Frequency / 1000.0;

    [Fact]
    public void A_distant_server_gets_a_window_that_fills_the_network()
    {
        var file = new Simulation();

        // 500 MB/s with 10 ms keep 5 MB on their way. Twice that is room to notice when more would fit.
        var rate = file.Transfer(megabytesPerSecond: 500, milliseconds: 10);

        Assert.InRange(file.Window.Size, 9_000_000, 11_000_000);
        Assert.InRange(rate, 490, 510);
    }

    [Fact]
    public void A_near_server_keeps_a_small_window()
    {
        var file = new Simulation();

        file.Transfer(megabytesPerSecond: 700, milliseconds: 0.3);

        Assert.Equal(MiB, file.Window.Size);
    }

    [Fact]
    public void A_slow_reader_gets_the_smallest_window_and_a_fast_one_a_larger_one_again()
    {
        var file = new Simulation();
        file.Transfer(megabytesPerSecond: 500, milliseconds: 10);

        file.Transfer(megabytesPerSecond: 500, milliseconds: 10, readerMegabytesPerSecond: 5);
        Assert.Equal(256 * KiB, file.Window.Size);

        file.Transfer(megabytesPerSecond: 500, milliseconds: 10);
        Assert.InRange(file.Window.Size, 9_000_000, 11_000_000);
    }

    [Theory]
    [InlineData(0, 256 * KiB)]
    [InlineData(300 * KiB, 300 * KiB)]
    [InlineData(4 * MiB, 4 * MiB)]
    public void A_file_stays_within_its_limit(int limit, int expected)
    {
        var file = new Simulation(perFile: limit);

        file.Transfer(megabytesPerSecond: 500, milliseconds: 10);

        Assert.Equal(expected, file.Window.Size);
    }

    [Fact]
    public void Files_together_stay_within_their_limit_and_share_it()
    {
        var budget = new TransferBudget(16 * MiB, 12 * MiB);
        var first = new Simulation(budget);
        first.Transfer(megabytesPerSecond: 800, milliseconds: 10);
        Assert.InRange(first.Window.Size, 8 * MiB, 12 * MiB);

        var all = Enumerable.Range(0, 11).Select(_ => new Simulation(budget)).Prepend(first).ToList();
        for (var i = 0; i < 10; i++)
        {
            all.ForEach(static f => f.Transfer(megabytesPerSecond: 800, milliseconds: 10, rounds: 1));
        }

        Assert.True(budget.Used <= 12 * MiB, $"{budget.Used}");
        Assert.True(first.Window.Size <= 6 * MiB, $"{first.Window.Size}");

        first.Window.Dispose();
        all.ForEach(static f => f.Window.Dispose());
        Assert.Equal(0, budget.Used);
    }

    [Fact]
    public void A_jump_starts_again()
    {
        var file = new Simulation();
        file.Transfer(megabytesPerSecond: 500, milliseconds: 10);

        file.Window.Reset(0);

        Assert.Equal(512 * KiB, file.Window.Size);
    }

    [Fact]
    public void Requests_fit_a_pooled_buffer_and_the_window()
    {
        var file = new Simulation();
        for (var i = 0; i < 20; i++)
        {
            Assert.InRange(file.Window.RequestSize, 192 * KiB, Math.Min(file.Window.Size, 960 * KiB));
            Assert.Equal(0, file.Window.RequestSize % SmbCredit.BytesPerCredit);
            file.Transfer(megabytesPerSecond: 900, milliseconds: 20, rounds: 1);
        }

        Assert.Equal(960 * KiB, file.Window.RequestSize);
    }

    [Fact]
    public void The_lowest_latency_is_forgotten_after_a_while()
    {
        var latency = new LowestLatency();
        Assert.Null(latency.Get());
        latency.Add(5, 0);
        latency.Add(9, 1);
        Assert.Equal(5, latency.Get());

        latency.Add(9, 11 * Stopwatch.Frequency);
        Assert.Equal(5, latency.Get());

        latency.Add(9, 22 * Stopwatch.Frequency);
        Assert.Equal(9, latency.Get());
    }

    [Fact]
    public void Without_a_setting_the_limit_follows_the_memory_of_the_process()
    {
        var budget = TransferBudget.For(new());

        Assert.Equal(16 * MiB, budget.PerFile);
        Assert.Equal(MiB, budget.Change(512 * KiB, MiB));
    }

    /// <summary>One file on a network with one speed and one delay. A window arrives once per round trip, or as fast as network and reader allow.</summary>
    private sealed class Simulation
    {
        private readonly LowestLatency latency = new();
        private double now;

        public Simulation(TransferBudget? budget = null, int perFile = 16 * MiB) =>
            Window = new(budget ?? new(perFile, 1024L * MiB), latency, isReading: true, 0);

        public TransferWindow Window { get; }

        /// <summary>Moves windows of data and returns the last speed in MB/s.</summary>
        public double Transfer(double megabytesPerSecond, double milliseconds, double readerMegabytesPerSecond = double.PositiveInfinity, int rounds = 40)
        {
            var rate = 0.0;
            for (var i = 0; i < rounds; i++)
            {
                var size = Window.Size;
                var network = Math.Max(milliseconds, size / megabytesPerSecond / 1000);
                var reader = size / readerMegabytesPerSecond / 1000;
                var total = Math.Max(network, reader);
                now += total * TicksPerMillisecond;
                latency.Add((long)(milliseconds * TicksPerMillisecond), (long)now);
                Window.Add(size, (long)(Math.Max(0, network - reader) * TicksPerMillisecond), (long)Math.Ceiling(now));
                rate = size / total / 1000;
            }

            return rate;
        }
    }
}
